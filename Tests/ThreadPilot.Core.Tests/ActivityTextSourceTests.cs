namespace ThreadPilot.Core.Tests
{
    using System.Text.RegularExpressions;

    // Activity and Diagnostics show these texts as they are written: a literal here stays English in every language.
    public sealed class ActivityTextSourceTests
    {
        // Method name, then the position of the first argument that reaches the screen.
        private static readonly (string Name, int First)[] Calls =
        [
            ("LogUserActionAsync", 1),
            ("LogInfoAsync", 1),
            ("LogSuccessAsync", 1),
            ("LogWarningAsync", 1),
            ("LogErrorAsync", 1),
            ("LogActivityAsync", 1),
            ("AuditAsync", 1),
            ("RecordAsync", 1),
            ("EndSessionAsync", 0),
            ("AddTimelineEvent", 0),
        ];

        [Fact]
        public void ActivityMessages_AreTakenFromTheLanguageFiles()
        {
            var root = FindRepositoryRoot();
            var found = new List<string>();

            foreach (var file in SourceFiles(root))
            {
                var source = File.ReadAllText(file);
                foreach (var (name, first) in Calls)
                {
                    foreach (Match call in Regex.Matches(source, $@"(?<![Ll]ogger\.|LoggingService\.)\b{name}\("))
                    {
                        var arguments = Arguments(source, call.Index + call.Length);

                        // The last argument of AddTimelineEvent is the severity, a fixed code translated by the view.
                        var count = name == "AddTimelineEvent" ? arguments.Count - 1 : arguments.Count;
                        for (var i = first; i < count; i++)
                        {
                            if (HasEnglishLiteral(arguments[i]))
                            {
                                var line = source.Take(call.Index).Count(c => c == '\n') + 1;
                                found.Add($"{Path.GetFileName(file)}:{line} {Regex.Replace(arguments[i], @"\s+", " ")}");
                            }
                        }
                    }
                }
            }

            Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
        }

        [Fact]
        public void DiagnosticsTexts_AreTakenFromTheLanguageFiles()
        {
            var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "ViewModels", "PerformanceViewModel.cs"));
            var found = Regex.Matches(source, @"(?:this\.\w+(?:Text|Status|Summary) =|parts\.Add\()[^;]*;")
                .Select(match => match.Value)
                .Where(HasEnglishLiteral)
                .ToList();

            Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
        }

        private static IEnumerable<string> SourceFiles(string root) =>
            Directory.EnumerateFiles(Path.Combine(root, "ViewModels"), "*.cs", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(Path.Combine(root, "Services"), "*.cs", SearchOption.AllDirectories))
                // The interfaces and the services that only forward what they are given.
                .Where(file => Path.GetFileName(file) is not ("IActivityAuditService.cs" or "IEnhancedLoggingService.cs"
                    or "ActivityAuditService.cs" or "EnhancedLoggingService.cs"));

        // A literal with an English word outside the translation calls. Dumps of fields for bug reports stay as they are.
        private static bool HasEnglishLiteral(string argument)
        {
            var text = argument;
            foreach (var translated in new[] { "UiText.Text(", "this.Localize(" })
            {
                for (var at = text.IndexOf(translated, StringComparison.Ordinal); at >= 0; at = text.IndexOf(translated, StringComparison.Ordinal))
                {
                    var end = at + translated.Length;
                    Arguments(text, end, out var after);
                    text = text.Remove(at, after - at);
                }
            }

            return Regex.Matches(text, "\"(?:[^\"\\\\]|\\\\.)*\"")
                .Select(match => Regex.Replace(match.Value, @"\{[^{}]*\}", string.Empty))
                .Where(literal => !Regex.IsMatch(literal, @"\b(PID|Guid|Rule|Action|Debug|DateRange):"))
                .Any(literal => Regex.IsMatch(literal, "[A-Za-z]{2,} [a-z]|^\"[A-Z][a-z]{2,}[ \"]|(enabled|disabled)"));
        }

        private static List<string> Arguments(string source, int start) => Arguments(source, start, out _);

        // Splits the argument list that starts right after its opening parenthesis.
        private static List<string> Arguments(string source, int start, out int after)
        {
            var arguments = new List<string>();
            var depth = 0;
            var last = start;
            var quoted = false;
            for (var i = start; i < source.Length; i++)
            {
                var c = source[i];
                if (quoted)
                {
                    if (c == '\\')
                    {
                        i++;
                    }
                    else
                    {
                        quoted = c != '"';
                    }
                }
                else if (c == '"')
                {
                    quoted = true;
                }
                else if (c is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (c is ')' or ']' or '}')
                {
                    if (depth-- == 0)
                    {
                        arguments.Add(source[last..i].Trim());
                        after = i + 1;
                        return arguments;
                    }
                }
                else if (c == ',' && depth == 0)
                {
                    arguments.Add(source[last..i].Trim());
                    last = i + 1;
                }
            }

            after = source.Length;
            return arguments;
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }
}
