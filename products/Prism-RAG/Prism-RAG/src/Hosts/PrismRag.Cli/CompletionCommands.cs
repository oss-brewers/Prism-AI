using System.CommandLine;

namespace PrismRag.Cli;

/// <summary>
/// <c>completion bash|zsh|fish|pwsh</c> (WP-9.4): the script that gives a shell completion of <c>prismrag</c>'s commands,
/// options and values. Each script asks the tool itself through the <c>[suggest:position]</c> directive, so that the
/// completions always match the installed version.
/// </summary>
internal static class CompletionCommands
{
    /// <summary>The shells a script is written for, with the script and where it is usually installed.</summary>
    public static IReadOnlyDictionary<string, (string Script, string Install)> Shells { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["bash"] = (
            """
            # prism-rag completion for bash: add to ~/.bashrc, or save as /etc/bash_completion.d/prismrag
            _prismrag_complete()
            {
                local IFS=$'\n'
                local completions
                completions=$(prismrag "[suggest:${COMP_POINT}]" "${COMP_LINE}" 2>/dev/null)
                COMPREPLY=( $(compgen -W "${completions}" -- "${COMP_WORDS[COMP_CWORD]}") )
            }
            complete -o default -F _prismrag_complete prismrag
            """,
            "prism-rag completion bash >> ~/.bashrc"),
        ["zsh"] = (
            """
            # prism-rag completion for zsh: add to ~/.zshrc
            _prismrag_complete()
            {
                local -a completions
                completions=("${(@f)$(prismrag "[suggest:${CURSOR}]" "${BUFFER}" 2>/dev/null)}")
                compadd -a completions
            }
            compdef _prismrag_complete prismrag
            """,
            "prism-rag completion zsh >> ~/.zshrc"),
        ["fish"] = (
            """
            # prism-rag completion for fish: save as ~/.config/fish/completions/prismrag.fish
            complete -c prismrag -f -a '(prismrag "[suggest:"(string length -- (commandline -cp))"]" (commandline -cp) 2>/dev/null)'
            """,
            "prism-rag completion fish > ~/.config/fish/completions/prismrag.fish"),
        ["pwsh"] = (
            """
            # prism-rag completion for PowerShell: add to $PROFILE
            Register-ArgumentCompleter -Native -CommandName prismrag -ScriptBlock {
                param($wordToComplete, $commandAst, $cursorPosition)
                prismrag "[suggest:$cursorPosition]" "$commandAst" 2>$null | ForEach-Object {
                    [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
                }
            }
            """,
            "prism-rag completion pwsh >> $PROFILE"),
    };

    public static Command Build(CliEnvironment environment)
    {
        var shell = new Argument<string>("shell") { Description = "bash, zsh, fish or pwsh." };
        shell.AcceptOnlyFromAmong([.. Shells.Keys]);
        var command = new Command("completion", "Print the script that completes prismrag's commands and options in a shell; install it as the script's first line says.") { shell };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var (script, install) = Shells[context.Parsed.GetValue(shell)!];
            if (context.Output.Format == OutputFormat.Json)
            {
                context.Output.Result(new { shell = context.Parsed.GetValue(shell), script, install }, string.Empty);
                return CliExitCodes.Success;
            }

            await context.Environment.Out.WriteLineAsync(script.AsMemory(), cancellationToken);
            return CliExitCodes.Success;
        }));
        return command;
    }
}
