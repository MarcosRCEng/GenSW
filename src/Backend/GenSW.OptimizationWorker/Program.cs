using System.Text.Json;
using System.Text.Json.Serialization;
using GenSW.Domain.Optimization;
using GenSW.OptimizationWorker;

OptimizationSolverResult result;
try
{
    if (OperatingSystem.IsLinux() && !LinuxWorkerSandbox.Install())
    {
        result = new(OptimizationNativeStatus.Error, "IsolamentoWorkerIndisponivel");
    }
    else
    {
        var request = await JsonSerializer.DeserializeAsync(Console.OpenStandardInput(),
            WorkerJsonContext.Default.OptimizationSolverRequest);
        result = request is null
            ? new(OptimizationNativeStatus.Error, "RequisicaoNativaInvalida")
            : HighsWorker.Solve(request);
    }
}
catch (JsonException)
{
    result = new(OptimizationNativeStatus.Error, "RequisicaoNativaInvalida");
}
catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
{
    result = new(OptimizationNativeStatus.Error, "BibliotecaNativaIndisponivel");
}
catch (IOException)
{
    result = new(OptimizationNativeStatus.Error, "CanalNativoInvalido");
}

await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(), result,
    WorkerJsonContext.Default.OptimizationSolverResult);

[JsonSerializable(typeof(OptimizationSolverRequest))]
[JsonSerializable(typeof(OptimizationSolverResult))]
internal partial class WorkerJsonContext : JsonSerializerContext;
