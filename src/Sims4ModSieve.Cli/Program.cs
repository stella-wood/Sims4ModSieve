using System.Text;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.Settings;

Console.OutputEncoding = new UTF8Encoding(false);
var dataDirectory = Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_DATA_DIR");
var settings = new DuplicateSettingsStore(dataDirectory: string.IsNullOrEmpty(dataDirectory) ? null : dataDirectory);
if (args is not ["game-index", "build", ..]
    and not ["check-health" or "scan-duplicates" or "scan-conflicts" or "scan-scripts", ..])
    return await CliCommands.RunAsync(args, settings, Console.Out, Console.Error);

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += OnCancel;
try { return await CliCommands.RunAsync(args, settings, Console.Out, Console.Error, cancellationToken: cancellation.Token); }
finally { Console.CancelKeyPress -= OnCancel; }

void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs)
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
}
