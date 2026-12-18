using Microsoft.Extensions.Hosting;

if (args.FirstOrDefault() is "legacy-reserve" or "legacy-verify" or "legacy-publish")
    return await LegacyAdoptionCommand.RunAsync(Host.CreateApplicationBuilder(args[1..]), args[0]);

if (args is ["platform-apply"])
    return await PlatformApplyCommand.RunAsync();

Console.Error.WriteLine("Informe platform-apply sem parâmetros ou um comando de adoção legada.");
return 1;
