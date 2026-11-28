using System.ComponentModel.DataAnnotations;
using GenSW.API.Authentication;
using GenSW.Infrastructure.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GenSW.API.Controllers;

[ApiController, Route("api/v1/auth/password-reset")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PasswordResetController(CatalogPasswordResets passwordResets, IConfiguration configuration) : ControllerBase
{
    // The grant sent to the verified account email authorizes this request.
    [AllowAnonymous]
    [EnableRateLimiting(ApiPolicyNames.LoginRateLimit)]
    [HttpPost("{grantId:guid}/complete")]
    public async Task<IActionResult> Complete(Guid grantId, CompletePasswordResetRequest request, CancellationToken ct)
    {
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);

        return await passwordResets.CompleteAsync(grantId, request.Code, request.Password, ct) switch
        {
            PasswordResetResult.Completed => NoContent(),
            PasswordResetResult.InvalidPassword => BadRequest(new { code = "senha_fora_da_politica" }),
            _ => BadRequest(new { code = "redefinicao_invalida" }),
        };
    }
}

public sealed class CompletePasswordResetRequest
{
    [Required, StringLength(CatalogPasswordResets.CodeLength, MinimumLength = CatalogPasswordResets.CodeLength)]
    public string Code { get; init; } = string.Empty;

    [Required, StringLength(1024)]
    public string Password { get; init; } = string.Empty;
}
