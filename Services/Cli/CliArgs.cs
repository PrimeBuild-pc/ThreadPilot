namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Text.Json;

    /// <summary>Reads the optional named arguments of a request; a wrong type is an ArgumentException (InvalidArguments).</summary>
    internal static class CliArgs
    {
        public static string? String(JsonElement args, string name) =>
            Get(args, name, JsonValueKind.String)?.GetString();

        public static int? Int(JsonElement args, string name, int min, int max)
        {
            var value = Get(args, name, JsonValueKind.Number);
            if (value is null)
            {
                return null;
            }

            if (!value.Value.TryGetInt32(out var number) || number < min || number > max)
            {
                throw new ArgumentException($"'{name}' must be a whole number between {min} and {max}.");
            }

            return number;
        }

        public static bool Bool(JsonElement args, string name)
        {
            var value = Get(args, name, null);
            return value?.ValueKind switch
            {
                null => false,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new ArgumentException($"'{name}' must be true or false."),
            };
        }

        /// <summary>A boolean that may be absent (null), so "not given" differs from false.</summary>
        public static bool? OptionalBool(JsonElement args, string name) =>
            Get(args, name, null) is { } value ? Bool(args, name) : null;

        /// <summary>An enum value by name, any case, dashes ignored ("above-normal" = AboveNormal); numbers are refused.</summary>
        public static T? Enum<T>(JsonElement args, string name)
            where T : struct, System.Enum
        {
            var text = String(args, name);
            if (text is null)
            {
                return null;
            }

            return System.Enum.TryParse<T>(text.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var value)
                && System.Enum.IsDefined(value)
                && !int.TryParse(text, out _)
                    ? value
                    : throw new ArgumentException($"'{name}' must be one of: {string.Join(", ", System.Enum.GetNames<T>())}.");
        }

        /// <summary>Gets --color: null when not given, empty for "none", else "#RRGGBB".</summary>
        public static string? Color(JsonElement args, string name)
        {
            var text = String(args, name);
            if (text is null)
            {
                return null;
            }

            return string.Equals(text, "none", System.StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : ThreadPilot.Helpers.ColorTag.Normalize(text) ?? throw new ArgumentException($"'{name}' must be a HEX color such as #30A46C, or 'none'.");
        }

        /// <summary>Gets a required string; empty counts as missing.</summary>
        public static string Required(JsonElement args, string name)
        {
            var value = String(args, name);
            return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"'{name}' is required.") : value;
        }

        private static JsonElement? Get(JsonElement args, string name, JsonValueKind? kind)
        {
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            return kind is null || value.ValueKind == kind
                ? value
                : throw new ArgumentException($"'{name}' has the wrong type (expected {kind.Value.ToString().ToLowerInvariant()}).");
        }
    }
}
