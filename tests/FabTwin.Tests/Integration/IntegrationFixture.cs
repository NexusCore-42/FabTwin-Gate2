using System.Diagnostics;
using System.Text;
using Xunit;

namespace FabTwin.Tests.Integration;

internal sealed class IntegrationFixture : IDisposable
{
    internal const string Scenario = """
        schemaVersion: 1
        seed: 73
        untilMicroseconds: 12
        maxEventsPerTime: 20
        maxDelta: 8
        commands:
          - id: domain-first
            atMicroseconds: 4
            phase: domain
            message: 'first: 物料 # preserved'
            then: 'zero-delay child'
            randomStream: shared
          - id: complete-first
            atMicroseconds: 4
            phase: completion
            message: "earlier phase"
          - id: availability
            atMicroseconds: 4
            phase: availability
            message: "next phase"
          - id: later
            atMicroseconds: 8
            phase: domain
            message: "later work"
            randomStream: shared
          - id: pending-after-horizon
            atMicroseconds: 20
            phase: domain
            message: "still in FEL"
        """;

    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    private readonly string _tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    private readonly string _directory;

    internal IntegrationFixture()
    {
        _directory = Path.Combine(_tempRoot, $"FabTwin.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    internal string At(string name) => Path.Combine(_directory, name);

    internal string Write(string name, string content)
    {
        var path = At(name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    internal static Task<ProcessResult> RunAsync(params string[] arguments) => RunAsync(TimeSpan.FromSeconds(45), arguments);

    internal static async Task<ProcessResult> RunAsync(TimeSpan timeLimit, params string[] arguments)
    {
        var targetDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = targetDirectory.Parent?.Name
            ?? throw new InvalidOperationException("The test build configuration could not be resolved.");
        var cli = Path.Combine(RepositoryRoot, "src", "FabTwin.Cli", "bin", configuration, targetDirectory.Name, "FabTwin.Cli.dll");
        Assert.True(File.Exists(cli), $"Build FabTwin.Cli before running integration tests. Expected {cli}.");

        var startInfo = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host
                ? host
                : "dotnet",
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(cli);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to launch FabTwin.Cli.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeLimit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            await process.WaitForExitAsync();
            throw new TimeoutException($"FabTwin.Cli {arguments[0]} did not exit in time.");
        }

        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }

    public void Dispose()
    {
        var directory = new DirectoryInfo(Path.GetFullPath(_directory));
        if (!string.Equals(directory.Parent?.FullName, _tempRoot, StringComparison.OrdinalIgnoreCase)
            || !directory.Name.StartsWith("FabTwin.Tests.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Test files must be contained in their temporary directory.");
        }

        Directory.Delete(directory.FullName, recursive: true);
    }

    private static string FindRepositoryRoot()
    {
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path is not null; path = path.Parent)
        {
            if (File.Exists(Path.Combine(path.FullName, "FabTwin.sln")))
            {
                return path.FullName;
            }
        }
        throw new InvalidOperationException("Unable to locate FabTwin.sln above the test assembly.");
    }
}

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    internal void AssertSuccess() => Assert.True(ExitCode == 0, $"Exit code {ExitCode}{Environment.NewLine}{StandardError}{StandardOutput}");
}
