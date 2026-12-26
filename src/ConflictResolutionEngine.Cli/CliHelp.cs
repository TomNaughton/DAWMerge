namespace ConflictResolutionEngine.Cli;

/// <summary>Help text rendering shared by the general and per-command help screens.</summary>
internal static class CliHelp
{
    public static void WriteGeneral(TextWriter writer, IReadOnlyList<CommandSpec> commands, string versionLine)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(versionLine);
        writer.WriteLine(versionLine);
        writer.WriteLine("usage: dawmerge <command> [options]");
        writer.WriteLine();
        writer.WriteLine("commands:");
        var width = 0;
        foreach (var command in commands)
        {
            width = Math.Max(width, command.Name.Length);
        }

        foreach (var command in commands)
        {
            writer.WriteLine("  " + command.Name.PadRight(width) + "  " + command.Summary);
        }

        writer.WriteLine();
        writer.WriteLine("global options:");
        WriteOptions(writer, GlobalOptions.Specs);
        writer.WriteLine();
        writer.WriteLine("Run 'dawmerge <command> --help' for command-specific options.");
    }

    public static void WriteCommand(TextWriter writer, CommandSpec command)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(command);
        writer.WriteLine(command.Usage);
        writer.WriteLine();
        writer.WriteLine(command.Summary);
        writer.WriteLine();
        if (command.Options.Count > 0)
        {
            writer.WriteLine("options:");
            WriteOptions(writer, command.Options);
            writer.WriteLine();
        }

        writer.WriteLine("global options:");
        WriteOptions(writer, GlobalOptions.Specs);
    }

    private static void WriteOptions(TextWriter writer, IReadOnlyList<OptionSpec> specs)
    {
        var labels = new List<string>(specs.Count);
        var width = 0;
        foreach (var spec in specs)
        {
            var label = spec.TakesValue ? spec.Name + " <value>" : spec.Name;
            labels.Add(label);
            width = Math.Max(width, label.Length);
        }

        for (var index = 0; index < specs.Count; index++)
        {
            var spec = specs[index];
            var help = spec.Help;
            if (spec.Required)
            {
                help = string.IsNullOrEmpty(help) ? "required" : help + " (required)";
            }

            if (spec.Repeatable)
            {
                help = string.IsNullOrEmpty(help) ? "repeatable" : help + " (repeatable)";
            }

            var line = "  " + labels[index].PadRight(width);
            writer.WriteLine(string.IsNullOrEmpty(help) ? line.TrimEnd() : line + "  " + help);
        }
    }
}
