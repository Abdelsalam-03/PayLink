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

            if (identity is null)
            {
                return new ActorContext(null, ActorRole.Anonymous, context.TraceIdentifier);
            }

            var roles = identity.FindAll(identity.RoleClaimType)
                .Select(claim => Enum.TryParse<ActorRole>(claim.Value, ignoreCase: false, out var role)
                    ? role
                    : ActorRole.Anonymous)
                .Where(role => role != ActorRole.Anonymous)
                .Distinct()
                .Take(2)
                .ToArray();

            if (roles.Length != 1)
            {
                return new ActorContext(null, ActorRole.Anonymous, context.TraceIdentifier);
            }

            if (roles[0] == ActorRole.System)
            {
                return new ActorContext(null, ActorRole.System, context.TraceIdentifier);
            }

            return Guid.TryParse(subject, out var accountId)
                ? new ActorContext(accountId, roles[0], context.TraceIdentifier)
                : new ActorContext(null, ActorRole.Anonymous, context.TraceIdentifier);
        }
    }
}
