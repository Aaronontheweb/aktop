namespace Aktop;

// aktop is a desktop app, so it prints nothing by default. Set AKTOP_LOG to debug, info, warning or error
// to send Akka.NET's log, including dead letters, to the console while investigating a problem.
internal static class AkkaLogging
{
    public const string Variable = "AKTOP_LOG";

    public static string Hocon(string? setting)
    {
        var level = setting?.Trim().ToUpperInvariant() switch
        {
            "DEBUG" => "DEBUG",
            "INFO" => "INFO",
            "WARNING" => "WARNING",
            "ERROR" => "ERROR",
            _ => "OFF"
        };
        var deadLetters = level == "OFF" ? "off" : "on";
        return $"""
            akka.loglevel = {level}
            akka.stdout-loglevel = {level}
            akka.log-dead-letters = {deadLetters}
            akka.log-dead-letters-during-shutdown = off
            """;
    }
}
