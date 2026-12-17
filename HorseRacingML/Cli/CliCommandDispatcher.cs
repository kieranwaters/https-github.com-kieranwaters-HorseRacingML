using System;
using System.Collections.Generic;
using System.Linq;

namespace HorseRacingML.Cli
{
    /// <summary>
    /// Finds the first registered CLI command whose flag appears in the
    /// argument list. Registration order is preserved from Program.cs so
    /// commands sharing a flag keep the original precedence.
    /// </summary>
    public sealed class CliCommandDispatcher
    {
        private readonly IReadOnlyList<ICliCommand> _commands;

        public CliCommandDispatcher(IEnumerable<ICliCommand> commands)
        {
            _commands = (commands ?? throw new ArgumentNullException(nameof(commands))).ToList();
        }

        public IReadOnlyList<ICliCommand> Commands => _commands;

        public ICliCommand? Find(string[] args)
        {
            if (args is null || args.Length == 0)
            {
                return null;
            }

            return _commands.FirstOrDefault(command => command.Matches(args));
        }
    }
}
