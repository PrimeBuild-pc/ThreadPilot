namespace ThreadPilot.Cli
{
    using System.Text;

    /// <summary>Splits a typed line into arguments the way a Windows shell does for tp: spaces separate, "double quotes" group.</summary>
    internal static class ShellLine
    {
        public static List<string> Split(string line)
        {
            var args = new List<string>();
            var current = new StringBuilder();
            var inQuotes = false;
            var started = false; // so "" gives an empty argument
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (c == '\\' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"'); // \" is a literal quote; other backslashes stay (paths)
                    started = true;
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = !inQuotes;
                    started = true;
                }
                else if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (started)
                    {
                        args.Add(current.ToString());
                        current.Clear();
                        started = false;
                    }
                }
                else
                {
                    current.Append(c);
                    started = true;
                }
            }

            if (inQuotes)
            {
                throw new FormatException("Missing closing quote.");
            }

            if (started)
            {
                args.Add(current.ToString());
            }

            return args;
        }
    }
}
