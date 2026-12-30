namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.Extensions.Logging;

    /// <summary>
    /// Forwards ILogger warnings and errors to ThreadPilot.log.
    /// </summary>
    /// <remarks>
    /// The target is attached after the container is built, because the logging service itself takes an ILogger.
    /// </remarks>
    public sealed class FileLoggerProvider : ILoggerProvider
    {
        // Refresh loops can raise the same warning for hundreds of processes, so each message is capped per window.
        internal const int MaxPerWindow = 5;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

        private readonly Dictionary<(string Category, string Template, Type? ExceptionType), Repeats> repeats = new();
        private readonly TimeProvider time;
        private volatile IEnhancedLoggingService? target;

        [ThreadStatic]
        private static bool forwarding;

        public FileLoggerProvider()
            : this(TimeProvider.System)
        {
        }

        internal FileLoggerProvider(TimeProvider time)
        {
            this.time = time;
        }

        public void Attach(IEnhancedLoggingService loggingService) => this.target = loggingService;

        public ILogger CreateLogger(string categoryName) => new ForwardingLogger(this, categoryName);

        public void Dispose() => this.target = null;

        private void Forward<TState>(string category, LogLevel level, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var service = this.target;

            // The logging service reports its own failures through ILogger: writing those back would loop.
            if (service == null || forwarding || category == typeof(EnhancedLoggingService).FullName)
            {
                return;
            }

            var message = formatter(state, exception);
            var template = (state as IReadOnlyList<KeyValuePair<string, object?>>)?
                .FirstOrDefault(pair => pair.Key == "{OriginalFormat}").Value as string;
            if (!this.TryCount((category, template ?? message, exception?.GetType()), out var suppressed))
            {
                return;
            }

            if (exception != null)
            {
                message += Environment.NewLine + exception;
            }

            if (suppressed > 0)
            {
                message += $" ({suppressed} similar entries were not written)";
            }

            forwarding = true;
            try
            {
                TaskSafety.FireAndForget(
                    service.LogSystemEventAsync(category[(category.LastIndexOf('.') + 1)..], message, level),
                    _ => { });
            }
            finally
            {
                forwarding = false;
            }
        }

        private bool TryCount((string Category, string Template, Type? ExceptionType) key, out int suppressed)
        {
            var now = this.time.GetUtcNow();
            lock (this.repeats)
            {
                if (!this.repeats.TryGetValue(key, out var entry))
                {
                    this.repeats[key] = entry = new Repeats { Start = now };
                }

                suppressed = 0;
                if (now - entry.Start >= Window)
                {
                    suppressed = entry.Suppressed;
                    entry.Start = now;
                    entry.Written = 0;
                    entry.Suppressed = 0;
                }

                if (entry.Written == MaxPerWindow)
                {
                    entry.Suppressed++;
                    return false;
                }

                entry.Written++;
                return true;
            }
        }

        private sealed class Repeats
        {
            public DateTimeOffset Start { get; set; }

            public int Written { get; set; }

            public int Suppressed { get; set; }
        }

        private sealed class ForwardingLogger(FileLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Warning and < LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (this.IsEnabled(logLevel))
                {
                    provider.Forward(category, logLevel, state, exception, formatter);
                }
            }
        }
    }
}
