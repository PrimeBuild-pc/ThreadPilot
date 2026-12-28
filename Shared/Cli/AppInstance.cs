// Compiled into both ThreadPilot.exe and tp.exe (linked file).
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.Threading;

    /// <summary>
    /// The mutex the app holds while it runs. The app creates it only after its own elevation check, so its presence
    /// also proves that a start through the launch task really ended with an elevated instance.
    /// </summary>
    public static class AppInstance
    {
        public const string MutexName = @"Global\ThreadPilot_SingleInstance";

        public static bool IsRunning()
        {
            try
            {
                if (!Mutex.TryOpenExisting(MutexName, out var mutex))
                {
                    return false;
                }

                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true; // it exists: created by an elevated process, which gives a normal one no rights on it
            }
        }
    }
}
