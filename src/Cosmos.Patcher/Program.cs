using Cosmos.Patcher;
using Cosmos.Patcher.Coverage;
using Spectre.Console.Cli;

CommandApp app = new();
app.Configure(config =>
{
    config.UseAssemblyInformationalVersion();
    config.AddCommand<PatchCommand>("patch");
    config.AddCommand<InstrumentCoverageCommand>("instrument-coverage");
});

// The exit code is the command's, so that a build can tell a failed run.
return app.Run(args);
