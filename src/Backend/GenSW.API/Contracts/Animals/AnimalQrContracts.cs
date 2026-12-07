namespace GenSW.API.Contracts.Animals;

public sealed record AnimalQrResponse(string Token);
public sealed record ResolveAnimalQrRequest(string? Token);
public sealed record AnimalQrAnimalResponse(Guid AnimalId);
