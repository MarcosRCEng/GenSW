using System.ComponentModel.DataAnnotations;

namespace GenSW.API.Contracts.Species;

public sealed record InitialAnimalSpeciesRequest([Required, StringLength(200)] string NomeComum, bool Ovipara);
