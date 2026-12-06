using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using GenSW.API.Authentication;
using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GenSW.API.Controllers;

[ApiController, Route("api/v1/platform/accounts"),
 Authorize(Policy = PlatformAuthentication.ManageAccountsPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PlatformAccountsController(
    CatalogDbContext catalog, CatalogPasswordResets passwordResets, AccountLifecycle lifecycle,
    IConfiguration configuration, ILogger<PlatformAccountsController> logger) : ControllerBase
{
    [HttpPost("enrollment-invitations")]
    public IActionResult IssueEnrollmentInvitation(IssueEnrollmentInvitationRequest request,
        [FromServices] EnrollmentInvitation invitations)
    {
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!CatalogSessionIdentity.TryReadSubjectAndSession(User, out var operatorId, out _))
            return Unauthorized();

        var email = request.Email.Trim();
        if (!EnrollmentInvitation.IsEligibleAddress(email))
            return Problem(statusCode: 400, title: "Informe um endereço de e-mail válido.");

        var expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(request.ValidForMinutes);
        var token = invitations.Issue(email, expiresAtUtc);
        logger.LogInformation("Operator {OperatorId} issued an ERP enrollment invitation.", operatorId);
        return Ok(new { path = $"/cadastro#convite={token}", expiresAtUtc });
    }

    [HttpPost("{id:guid}/password-reset")]
    public async Task<IActionResult> IssuePasswordReset(Guid id, CancellationToken ct)
    {
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!CatalogSessionIdentity.TryReadSubjectAndSession(User, out var operatorId, out _))
            return Unauthorized();

        await passwordResets.IssueAsync(id, operatorId, ct);
        return Accepted();
    }

    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!CatalogSessionIdentity.TryReadSubjectAndSession(User, out var operatorId, out _))
            return Unauthorized();

        var state = await catalog.Accounts.AsNoTracking().Where(row => row.Id == id)
            .Select(row => (CatalogAccountState?)row.State).SingleOrDefaultAsync(ct);
        if (state is null)
            return NotFound();
        if (state == CatalogAccountState.Pending)
            return Conflict(new { code = "conta_nao_ativada" });

        var result = await lifecycle.DeactivateAsync(id, ct);
        logger.LogInformation("Operator {OperatorId} requested deactivation for ERP account {AccountId}: {Result}.",
            operatorId, id, result);
        return result == AccountDeactivation.Inactive
            ? Ok(new { state = "inactive" })
            : Accepted(new { state = "deactivating" });
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IssueEnrollmentInvitationRequest(
    [Required, StringLength(254)] string Email,
    [Range(1, EnrollmentInvitation.MaximumLifetimeMinutes)] int ValidForMinutes = EnrollmentInvitation.MaximumLifetimeMinutes);
