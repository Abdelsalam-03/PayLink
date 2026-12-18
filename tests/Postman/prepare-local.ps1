param(
    [Guid]$CustomerId = [Guid]::Empty
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$compose = @('-f', (Join-Path $repo 'compose.yaml'), '-f', (Join-Path $repo 'compose.part3.yaml'))

function Invoke-LocalSql([string]$sql) {
    $sql | docker compose @compose exec -T db psql -U paylink -d paylink -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) {
        throw "The local PostgreSQL setup failed with exit code $LASTEXITCODE."
    }
}

if ($CustomerId -ne [Guid]::Empty) {
    # The current local sender never reveals the OTP, and verify-mobile requires
    # a token that inactive customers cannot obtain. This bypass is test-only.
    Invoke-LocalSql @"
UPDATE accounts_wallet.accounts
SET mobile_verified = true,
    is_active = true,
    verification_level = 'Basic',
    daily_limit = 5000,
    mobile_code_hash = NULL,
    mobile_code_expires_at_utc = NULL,
    mobile_code_attempts = 0,
    version = version + 1
WHERE account_id = '$CustomerId' AND role = 'Customer';
"@
    Write-Output "Activated disposable test customer $CustomerId."
    return
}

$adminId = '10000000-0000-4000-8000-000000000001'
$agentId = '10000000-0000-4000-8000-000000000002'
$supportId = '10000000-0000-4000-8000-000000000003'
$agentWalletId = '10000000-0000-4000-8000-000000000004'

function TokenHash([string]$value) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($value)
        $digest = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($digest)).Replace('-', '')
    }
    finally {
        $sha.Dispose()
    }
}

$adminHash = TokenHash 'local-demo-admin-token'
$agentHash = TokenHash 'local-demo-agent-token'
$supportHash = TokenHash 'local-demo-support-token'

# Session-only staff identities for a disposable local stack. Their password
# hashes are placeholders and cannot be used with /api/accounts/login.
Invoke-LocalSql @"
INSERT INTO accounts_wallet.accounts
    (account_id, role, display_name, mobile_number, password_hash,
     is_active, verification_level, mobile_verified, daily_limit, created_at_utc)
VALUES
    ('$adminId', 'Administrator', 'Demo Admin', 'demo-admin', 'session-only',
     true, 'Basic', true, 5000, now()),
    ('$agentId', 'Agent', 'Demo Agent', 'demo-agent', 'session-only',
     true, 'Basic', true, 5000, now()),
    ('$supportId', 'Support', 'Demo Support', 'demo-support', 'session-only',
     true, 'Basic', true, 5000, now())
ON CONFLICT (account_id) DO NOTHING;

INSERT INTO accounts_wallet.wallets (wallet_id, owner_account_id)
VALUES ('$agentWalletId', '$agentId')
ON CONFLICT (owner_account_id) DO NOTHING;

INSERT INTO accounts_wallet.access_sessions
    (token_hash, account_id, expires_at_utc, created_at_utc)
VALUES
    ('$adminHash', '$adminId', now() + interval '1 day', now()),
    ('$agentHash', '$agentId', now() + interval '1 day', now()),
    ('$supportHash', '$supportId', now() + interval '1 day', now())
ON CONFLICT (token_hash)
DO UPDATE SET expires_at_utc = EXCLUDED.expires_at_utc;
"@

Write-Output 'Seeded local administrator, agent, support, and agent wallet.'
