using System.Security.Claims;
using PayLink.BuildingBlocks.Contracts.Identity;

namespace PayLink.Api.Middleware;

internal sealed class HttpActorContext(IHttpContextAccessor accessor) : IActorContext
{
    public ActorContext Current
    {
        get
        {
            var context = accessor.HttpContext ??
                throw new InvalidOperationException("Background work must use the actor in its persisted envelope.");
            var identity = context.User.Identities.FirstOrDefault(identity => identity.IsAuthenticated);
            var subject = identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? identity?.FindFirst("sub")?.Value;

            if (identity is null || !Guid.TryParse(subject, out var accountId))
            {
                return new ActorContext(null, ActorRole.Anonymous, context.TraceIdentifier);
            }

            var roles = identity.FindAll(identity.RoleClaimType)
                .Select(claim => claim.Value switch
                {
                    "Customer" => ActorRole.Customer,
                    "Agent" => ActorRole.Agent,
                    "Support" => ActorRole.Support,
                    "Admin" or "Administrator" => ActorRole.Administrator,
                    _ => ActorRole.Anonymous
                })
                .Where(role => role != ActorRole.Anonymous)
                .Distinct()
                .Take(2)
                .ToArray();

            return new ActorContext(accountId, roles.Length == 1 ? roles[0] : ActorRole.Anonymous, context.TraceIdentifier);
        }
    }
}
