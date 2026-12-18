using Akka.Actor;
using Akka.Configuration;
using Xunit;

namespace Aktop.Tests;

public class AkkaLoggingSpecs
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("verbose")]
    public async Task Logging_is_off_unless_asked_for(string? setting)
    {
        var settings = await StartAndRead(setting);
        Assert.Equal(("OFF", "OFF", 0), settings);
    }

    [Theory]
    [InlineData("debug", "DEBUG")]
    [InlineData(" Info ", "INFO")]
    [InlineData("WARNING", "WARNING")]
    [InlineData("error", "ERROR")]
    public async Task AKTOP_LOG_turns_the_console_log_on(string setting, string level)
    {
        var settings = await StartAndRead(setting);
        Assert.Equal(level, settings.Level);
        Assert.Equal(level, settings.Stdout);
        Assert.True(settings.DeadLetters > 0);
    }

    private static async Task<(string Level, string Stdout, int DeadLetters)> StartAndRead(string? setting)
    {
        var system = ActorSystem.Create("logging", ConfigurationFactory.ParseString(AkkaLogging.Hocon(setting)));
        try
        {
            var s = system.Settings;
            return (s.LogLevel, s.StdoutLogLevel, s.LogDeadLetters);
        }
        finally
        {
            await system.Terminate().WaitAsync(TestContext.Current.CancellationToken);
        }
    }
}
