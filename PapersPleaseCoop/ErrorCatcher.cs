using BepInEx.Logging;
using PapersPleaseCoop.Net;

namespace PapersPleaseCoop;

/// Remembers the last error logged by anything (the game, Unity, BepInEx, this mod), so a guest can
/// report it to the host and the host's log shows what went wrong on the friend's PC.
internal sealed class ErrorCatcher : ILogListener
{
    public LogLevel LogLevelFilter => LogLevel.Error | LogLevel.Fatal;

    public void LogEvent(object sender, LogEventArgs e)
    {
        if ((e.Level & (LogLevel.Error | LogLevel.Fatal)) == 0) return;
        string text = $"[{e.Source?.SourceName}] {e.Data}";
        Lockstep.LastError = text.Length > 300 ? text.Substring(0, 300) : text;
    }

    public void Dispose() { }
}
