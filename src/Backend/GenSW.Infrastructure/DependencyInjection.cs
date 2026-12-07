using GenSW.Infrastructure.Accounts;
using GenSW.Infrastructure.Catalog;
using GenSW.Application.Accounts;
using GenSW.Application.Authentication;
using GenSW.Application.People;
using GenSW.Application.Species;
using GenSW.Application.Breeds;
using GenSW.Application.Varieties;
using GenSW.Application.Animals;
using GenSW.Infrastructure.Animals;
using GenSW.Infrastructure.Animals.Identificacoes;
using GenSW.Application.Animals.Identificacoes;
using GenSW.Infrastructure.Animals.Registros;
using GenSW.Application.Animals.Registros;
using GenSW.Infrastructure.Animals.Filiacoes;
using GenSW.Application.Animals.Filiacoes;
using GenSW.Infrastructure.Animals.Cruzamentos;
using GenSW.Application.Animals.Cruzamentos;
using GenSW.Infrastructure.Animals.CiclosReprodutivos;
using GenSW.Infrastructure.Animals.Proles;
using GenSW.Application.Animals.Proles;
using GenSW.Application.Animals.CiclosReprodutivos;
using GenSW.Infrastructure.Animals.ProducaoOvos;
using GenSW.Application.Animals.ProducaoOvos;
using GenSW.Infrastructure.Authentication;
using GenSW.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using GenSW.Infrastructure.People;
using GenSW.Infrastructure.Species;
using GenSW.Infrastructure.Breeds;
using GenSW.Infrastructure.Varieties;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace GenSW.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityPersistence(configuration);
        services.AddScoped<CatalogBindings>();
        services.AddScoped<CatalogLicenses>();
        services.AddScoped<CatalogCredentialRevocation>();
        services.AddScoped<CatalogPasswordResets>();
        services.AddScoped<AccountScope>();
        services.AddScoped<IErpAccountScope>(provider => provider.GetRequiredService<AccountScope>());
        services.AddScoped<IAccountDestinationVerifier, PostgreSqlAccountDestination>();
        services.AddSingleton(provider => new AccountResources(configuration, provider.GetRequiredService<IDataProtectionProvider>()));
        services.AddSingleton<AccountRevocations>();
        services.AddScoped<AccountLifecycle>();
        services.AddScoped<GenSWDbContext>(provider =>
            new GenSWDbContext(provider.GetRequiredService<AccountScope>().DatabaseOptions));

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>());
        services
            .AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateOnStart();

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer();
        services.AddAuthorization();
        services.AddPlatformAuthentication();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IConfigureOptions<JwtBearerOptions>, JwtBearerOptionsSetup>());
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<RefreshTokenProtector>();
        services.TryAddSingleton<IAccessTokenService, JwtAccessTokenService>();
        services.TryAddScoped<IAuthenticationSessionService, AuthenticationSessionService>();
        services.AddScoped<IPessoaRepository, PessoaRepository>();
        services.AddScoped<GenSW.Application.Inventory.IInventoryRepository, GenSW.Infrastructure.Inventory.InventoryRepository>();
        services.AddScoped<GenSW.Application.MaterialCosts.IMaterialCostRepository, GenSW.Infrastructure.MaterialCosts.MaterialCostRepository>();
        services.AddDataProtection();
        services.AddScoped<GenSW.Application.EggBridge.IEggBridgePreviewProtector, GenSW.Infrastructure.EggBridge.EggBridgePreviewProtector>();
        services.AddScoped<GenSW.Application.EggBridge.IEggBridgeRepository, GenSW.Infrastructure.EggBridge.EggBridgeRepository>();
        services.AddScoped<GenSW.Application.Production.IProductionRepository, GenSW.Infrastructure.Production.ProductionRepository>();
        services.AddScoped<GenSW.Application.Formulation.IFormulationRepository, GenSW.Infrastructure.Formulation.FormulationRepository>();
        services.AddScoped<GenSW.Application.Optimization.IOptimizationRepository, GenSW.Infrastructure.Optimization.OptimizationRepository>();
        services.AddSingleton<GenSW.Domain.Optimization.IOptimizationSolver, GenSW.Infrastructure.Optimization.HighsProcessSolver>();
        services.AddHostedService<GenSW.Infrastructure.Optimization.OptimizationRecovery>();
        services.AddScoped<GenSW.Application.Properties.IPropriedadeRepository, GenSW.Infrastructure.Properties.PropriedadeRepository>();
        services.AddScoped<GenSW.Application.Financial.IFinancialRepository, GenSW.Infrastructure.Financial.FinancialRepository>();
        services.AddScoped<IEspecieRepository, EspecieRepository>();
        services.AddScoped<IRacaRepository, RacaRepository>();
        services.AddScoped<IVariedadeRepository, VariedadeRepository>();
        services.AddScoped<IAnimalRepository, AnimalRepository>();
        services.AddScoped<IAnimalMutationGuard, AnimalMutationGuard>();
        services.AddScoped<GenSW.Application.Images.IImageRepository, GenSW.Infrastructure.Images.ImageRepository>();
        services.AddScoped<GenSW.Infrastructure.Images.PrivateImageStorage>(provider =>
        {
            var account = provider.GetRequiredService<AccountScope>();
            return new GenSW.Infrastructure.Images.PrivateImageStorage(
                () => new GenSW.Infrastructure.Images.AccountPrivateVolume(account.PrivateRoot, account.VolumeId), configuration);
        });
        services.AddScoped<GenSW.Application.Images.IPrivateImageStorage>(provider =>
            provider.GetRequiredService<GenSW.Infrastructure.Images.PrivateImageStorage>());
        services.AddSingleton<GenSW.Application.Images.IImageProcessor, GenSW.Infrastructure.Images.MagickImageProcessor>();
        services.AddScoped<GenSW.Application.Animals.Pesagens.IPesagemRepository, GenSW.Infrastructure.Animals.Pesagens.PesagemRepository>();
        services.AddScoped<IIdentificacaoAnimalRepository, IdentificacaoAnimalRepository>();
        services.AddScoped<IRegistroAnimalRepository, RegistroAnimalRepository>();
        services.AddScoped<IFiliacaoAnimalRepository, FiliacaoAnimalRepository>();
        services.AddScoped<IProgenitorQuery, ProgenitorQuery>();
        services.AddScoped<GenSW.Application.Animals.Tree.IAnimalTreeQuery, AnimalTreeQuery>();
        services.AddScoped<ICruzamentoRepository, CruzamentoRepository>();
        services.AddScoped<ICicloReprodutivoRepository, CicloReprodutivoRepository>();
        services.AddScoped<IProleRepository, ProleRepository>();
        services.AddScoped<IProducaoOvoRepository, ProducaoOvoRepository>();
        services.AddScoped<IAnimalCodeAllocator, PostgreSqlAnimalCodeAllocator>();

        return services;
    }

    public static IServiceCollection AddIdentityPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("GenSWCatalog");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:GenSWCatalog is required to configure central identity.");
        }

        services.AddDbContext<CatalogDbContext>(options => options.UseNpgsql(connectionString));

        services
            .AddIdentityCore<CatalogUser>(options =>
            {
                options.Password.RequiredLength = 15;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;

                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<CatalogDbContext>();

        return services;
    }
}
