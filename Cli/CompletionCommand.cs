namespace ThreadPilot.Cli
{
    using System.CommandLine;

    /// <summary>tp completion powershell: prints the tab-completion script (System.CommandLine's [suggest] directive does the work).</summary>
    internal static class CompletionCommand
    {
        // Kept in one line per statement so it reads well when added to $PROFILE.
        internal const string PowerShellScript = """
            Register-ArgumentCompleter -Native -CommandName tp, tp.exe -ScriptBlock {
                param($wordToComplete, $commandAst, $cursorPosition)
                tp "[suggest:$cursorPosition]" "$commandAst" | ForEach-Object {
                    [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
                }
            }
            """;

        public static Command Create()
        {
            var group = new Command("completion", "Print a shell script that adds tab completion for tp.");
            var powershell = new Command("powershell", "PowerShell: run  tp completion powershell >> $PROFILE  then open a new terminal.");
            powershell.SetAction(_ => Console.Out.WriteLine(PowerShellScript));
            group.Subcommands.Add(powershell);
            return group;
        }
    }
}
