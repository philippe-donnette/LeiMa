using System.ComponentModel.DataAnnotations;
using LeiMa.Common.Testing;
using LeiMa.Runner.Api;
using LeiMa.Runner.Application.TaskExecution;
using LeiMa.Runner.Infrastructure.Http;
using Microsoft.Extensions.Configuration;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the <c>Runner:Execution</c> configuration: its defaults, its ranges and that the Api applies it. The first tests need no database.</summary>
[Collection(PostgresCollection.Name)]
public class RunnerExecutionOptionsTests(PostgreSqlFixture postgres)
{
    private static List<ValidationResult> Check(RunnerExecutionOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    [Fact]
    public void Defaults_AreTheOnesOfTheExecutorAndTheClient()
    {
        var options = new RunnerExecutionOptions();

        Assert.Empty(Check(options));
        Assert.Equal(TaskExecutionOptions.Default, options.ToExecutionOptions());
        Assert.Equal(TaskClientOptions.Default, options.ToClientOptions());
    }

    [Fact]
    public void AppSettings_ListTheDefaults_SoThatTheFileAndTheClassDoNotDrift()
    {
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();

        var fromFile = configuration.GetSection(RunnerExecutionOptions.SectionName).Get<RunnerExecutionOptions>();

        Assert.NotNull(fromFile);
        Assert.Equal(new RunnerExecutionOptions().ToExecutionOptions(), fromFile.ToExecutionOptions());
        Assert.Equal(new RunnerExecutionOptions().ToClientOptions(), fromFile.ToClientOptions());
    }

    [Fact]
    public void Values_AtTheLimits_AreValid()
    {
        var lowest = new RunnerExecutionOptions { MaxOutputBytes = 1, MaxRetries = 0, RetryDelaySeconds = 1, AttemptTimeoutSeconds = 1 };
        var highest = new RunnerExecutionOptions
        {
            MaxOutputBytes = TaskClientRegistration.MaxResponseBytes,
            MaxRetries = TaskClientOptions.MaxRetriesLimit,
            RetryDelaySeconds = 600,
            AttemptTimeoutSeconds = 600,
        };

        Assert.Empty(Check(lowest));
        Assert.Empty(Check(highest));
        Assert.Equal(1, lowest.ToExecutionOptions().MaxOutputBytes);
        Assert.Equal(new TaskClientOptions(0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)), lowest.ToClientOptions());
        Assert.Equal(TaskClientRegistration.MaxResponseBytes, highest.ToExecutionOptions().MaxOutputBytes);
        Assert.Equal(new TaskClientOptions(TaskClientOptions.MaxRetriesLimit, TaskClientOptions.LongestTime, TaskClientOptions.LongestTime), highest.ToClientOptions());
    }

    [Theory]
    [InlineData(nameof(RunnerExecutionOptions.MaxOutputBytes), 0)]
    [InlineData(nameof(RunnerExecutionOptions.MaxOutputBytes), TaskClientRegistration.MaxResponseBytes + 1)]
    [InlineData(nameof(RunnerExecutionOptions.MaxRetries), -1)]
    [InlineData(nameof(RunnerExecutionOptions.MaxRetries), TaskClientOptions.MaxRetriesLimit + 1)]
    [InlineData(nameof(RunnerExecutionOptions.RetryDelaySeconds), 0)]
    [InlineData(nameof(RunnerExecutionOptions.RetryDelaySeconds), 601)]
    [InlineData(nameof(RunnerExecutionOptions.AttemptTimeoutSeconds), 0)]
    [InlineData(nameof(RunnerExecutionOptions.AttemptTimeoutSeconds), 601)]
    public void Values_OutOfRange_AreRefusedByName(string property, int value)
    {
        var options = new RunnerExecutionOptions();
        typeof(RunnerExecutionOptions).GetProperty(property)!.SetValue(options, value);

        var result = Assert.Single(Check(options));

        Assert.Equal([property], result.MemberNames);
    }

    [RequiresDockerFact]
    public async Task Startup_NothingConfigured_UsesTheDefaults()
    {
        await using var api = await RunnerApiHost.CreateAsync(postgres);

        Assert.Equal(TaskExecutionOptions.Default, api.GetRequiredService<TaskExecutionOptions>());
        Assert.Equal(TaskClientOptions.Default, api.GetRequiredService<TaskClientOptions>());
    }

    [RequiresDockerFact]
    public async Task Startup_ValuesConfigured_AreAppliedToTheExecutorAndTheClient()
    {
        await using var api = await RunnerApiHost.CreateAsync(
            postgres,
            ("Runner:Execution:MaxOutputBytes", "5000"),
            ("Runner:Execution:MaxRetries", "4"),
            ("Runner:Execution:RetryDelaySeconds", "3"),
            ("Runner:Execution:AttemptTimeoutSeconds", "20"));

        Assert.Equal(5000, api.GetRequiredService<TaskExecutionOptions>().MaxOutputBytes);
        var client = api.GetRequiredService<TaskClientOptions>();
        Assert.Equal(4, client.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(3), client.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(20), client.AttemptTimeout);
    }

    [RequiresDockerFact]
    public async Task Startup_ValueOutOfRange_StopsTheServiceNamingTheValue()
    {
        (string Key, string Value)[] outOfRange = [("MaxOutputBytes", "0"), ("MaxRetries", "11"), ("RetryDelaySeconds", "0"), ("AttemptTimeoutSeconds", "601")];

        foreach (var (key, value) in outOfRange)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => RunnerApiHost.CreateAsync(postgres, ($"Runner:Execution:{key}", value)));

            Assert.Contains(key, error.ToString());
        }
    }
}
