using GenSW.API.Authentication;
using System.Globalization;
using System.Security.Cryptography;
using GenSW.API.Contracts.Animals;
using GenSW.Application.Accounts;
using GenSW.Application.Animals;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace GenSW.API.Controllers;

[AnimalsModule]
[ApiController]
[Authorize]
[Route("api/v1/animais")]
public sealed class AnimalFieldLinksController(
    IAnimalService animals, IErpAccountScope account, IDataProtectionProvider protection) : ControllerBase
{
    [HttpGet("{id:guid}/qr")]
    [ProducesResponseType<AnimalQrResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AnimalQrResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var animal = await animals.GetByIdAsync(id, cancellationToken);
        if (animal is null)
            return NotFound();

        var token = WebEncoders.Base64UrlEncode(Protector().Protect(animal.Id.ToByteArray()));
        return Ok(new AnimalQrResponse(token));
    }

    [HttpPost("qr/resolver")]
    [RequestSizeLimit(1024)]
    [ProducesResponseType<AnimalQrAnimalResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AnimalQrAnimalResponse>> Resolve(
        ResolveAnimalQrRequest request, CancellationToken cancellationToken)
    {
        if (request.Token is not { Length: > 0 and <= 256 })
            return NotFound();

        byte[] value;
        try
        {
            value = Protector().Unprotect(WebEncoders.Base64UrlDecode(request.Token));
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return NotFound();
        }

        if (value.Length != 16)
            return NotFound();

        var animal = await animals.GetByIdAsync(new Guid(value), cancellationToken);
        return animal is null ? NotFound() : Ok(new AnimalQrAnimalResponse(animal.Id));
    }

    private IDataProtector Protector()
    {
        var destination = account.Current;
        return protection.CreateProtector("gensw-animal-qr/v1",
            destination.AccountId.ToString("D"), destination.BindingId.ToString("D"),
            destination.BindingRevision.ToString(CultureInfo.InvariantCulture));
    }
}
