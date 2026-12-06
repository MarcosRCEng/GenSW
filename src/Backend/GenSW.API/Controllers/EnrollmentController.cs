using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using GenSW.API.Authentication;
using GenSW.Infrastructure.Enrollment;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GenSW.API.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/v1/enrollment")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EnrollmentController(IEnumerable<EnrollmentService> services, IConfiguration configuration,
    EnrollmentInvitation invitations) : ControllerBase
{
    internal const string RatePolicy = "Enrollment";
    private readonly EnrollmentService? enrollment = services.SingleOrDefault();

    [HttpGet("availability")]
    public IActionResult Availability() => Ok(new { enabled = enrollment is not null });

    [HttpPost("invitation")]
    [EnableRateLimiting(RatePolicy)]
    public IActionResult ReadInvitation(EnrollmentInvitationRequest request)
    {
        if (enrollment is null)
            return NotFound();
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        var email = invitations.Read(request.Invitation);
        return email is null ? InvalidInvitation() : Ok(new { email });
    }

    [HttpPost]
    [EnableRateLimiting(RatePolicy)]
    public async Task<IActionResult> RequestEnrollment(EnrollmentRequest request, CancellationToken ct)
    {
        if (enrollment is null)
            return NotFound();
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        var name = request.Name.Trim();
        var address = request.Email.Trim();
        // Match the existing Identity username policy: the verified email is the ERP login.
        if (name.Length == 0 || name.Any(char.IsControl) || !EnrollmentInvitation.IsEligibleAddress(address))
            return Problem(statusCode: 400, title: "Confira seu nome e endereço de e-mail.");
        var invitedAddress = invitations.Read(request.Invitation);
        if (invitedAddress is null || !string.Equals(invitedAddress, address, StringComparison.OrdinalIgnoreCase))
            return InvalidInvitation();

        var id = await enrollment.RequestAsync(name, invitedAddress, request.Password, request.RequestId, ct);
        return Accepted(new { enrollmentId = id });
    }

    [HttpPost("{id:guid}/confirm")]
    [EnableRateLimiting(RatePolicy)]
    public async Task<IActionResult> Confirm(Guid id, ConfirmEnrollmentRequest request, CancellationToken ct)
    {
        if (enrollment is null)
            return NotFound();
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!await enrollment.ConfirmAsync(id, request.Code ?? "", ct))
            return Problem(statusCode: 400, title: "Não foi possível confirmar a inscrição.");
        return Accepted(new { state = "provisioning" });
    }

    [HttpPost("{id:guid}/resend")]
    [EnableRateLimiting(RatePolicy)]
    public async Task<IActionResult> Resend(Guid id, CancellationToken ct)
    {
        if (enrollment is null)
            return NotFound();
        if (!SessionRequest.IsTrustedOrigin(Request, configuration))
            return StatusCode(StatusCodes.Status403Forbidden);
        await enrollment.ResendAsync(id, ct);
        return Accepted();
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Status(Guid id, CancellationToken ct) => enrollment is null
        ? NotFound()
        : Ok(new { state = await enrollment.StateAsync(id, ct) });

    private ObjectResult InvalidInvitation() =>
        Problem(statusCode: 403, title: "O convite é inválido ou expirou.");
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EnrollmentRequest(
    [Required, StringLength(200)] string Name,
    [Required, StringLength(254)] string Email,
    [Required, StringLength(128, MinimumLength = 15)] string Password,
    [Required, StringLength(EnrollmentInvitation.MaximumTokenLength)] string Invitation,
    Guid? RequestId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EnrollmentInvitationRequest(
    [Required, StringLength(EnrollmentInvitation.MaximumTokenLength)] string Invitation);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConfirmEnrollmentRequest([StringLength(64)] string? Code);
