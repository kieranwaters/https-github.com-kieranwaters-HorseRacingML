using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Cli
{
    /// <summary>
    /// One console/one-off entry point selected by a <c>--flag</c> in the
    /// command line. Program.cs registers every implementation behind
    /// <see cref="CliCommandDispatcher"/> so each command is a normal class
    /// rather than a giant top-level block in Program.cs.
    /// </summary>
    public interface ICliCommand
    {
        /// <summary>True when this command recognises one of its flags in <paramref name="args"/>.</summary>
        bool Matches(string[] args);

        /// <summary>Runs the command and returns the process exit code.</summary>
        Task<int> ExecuteAsync(CliCommandContext context, string[] args);
    }

    /// <summary>
    /// Shared dependencies for CLI commands. The configuration is the web
    /// host's mutable configuration manager so commands can still override
    /// settings (for example <c>--disable-pace-features</c>) before constructing
    /// trainers/benchmarks.
    /// </summary>
    public sealed class CliCommandContext
    {
        public IConfiguration Configuration { get; init; } =
            new ConfigurationBuilder().Build();

        public IServiceProvider Services { get; init; } =
            new EmptyServiceProvider();

        public string ConnectionString { get; init; } = string.Empty;

        private sealed class EmptyServiceProvider : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
