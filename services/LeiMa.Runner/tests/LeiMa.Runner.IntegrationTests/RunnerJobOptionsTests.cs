using System.ComponentModel.DataAnnotations;
using LeiMa.Common.Testing;
using LeiMa.Runner.Api;
using LeiMa.Runner.Infrastructure.Queue;
using Microsoft.Extensions.Configuration;

namespace LeiMa.Runner.IntegrationTests;

/// <summary>Tests the job settings in the <c>Runner</c> configuration section: their defaults, ranges and that the Api applies them.</summary>
[Collection(PostgresCollection.Name)]
public class RunnerJobOptionsTests(PostgreSqlFixture postgres)
{
    private static List<ValidationResult> Check(RunnerJobOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    [Fact]
    public void Defaults_AreValidAndRunFourJobs()
    {
        var options = new RunnerJobOptions();

        Assert.Empty(Check(options));
        Assert.Equal(new JobQueueOptions(true, 4, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)), options.ToQueueOptions());
    }

    [Fact]
    public void AppSettings_ListTheDefaults_SoThatTheFileAndTheClassDoNotDrift()
    {
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();
        var section = configuration.GetSection(RunnerJobOptions.SectionName);

        Assert.Equal(new RunnerJobOptions().ToQueueOptions(), section.Get<RunnerJobOptions>()!.ToQueueOptions());
        Assert.All(
            [nameof(RunnerJobOptions.RunJobs), nameof(RunnerJobOptions.MaxConcurrentJobs), nameof(RunnerJobOptions.QueuePollSeconds), nameof(RunnerJobOptions.LeaseSeconds)],
            key => Assert.NotNull(section[key]));
    }

    [Theory]
    [InlineData(1, 1, 5)]
    [InlineData(100, 60, 3600)]
    public void Values_AtTheLimits_AreValid(int concurrent, int pollSeconds, int leaseSeconds)
    {
        var options = new RunnerJobOptions { MaxConcurrentJobs = concurrent, QueuePollSeconds = pollSeconds, LeaseSeconds = leaseSeconds };

        Assert.Empty(Check(options));
    }

    [Theory]
    [InlineData(nameof(RunnerJobOptions.MaxConcurrentJobs), 0)]
    [InlineData(nameof(RunnerJobOptions.MaxConcurrentJobs), 101)]
    [InlineData(nameof(RunnerJobOptions.QueuePollSeconds), 0)]
    [InlineData(nameof(RunnerJobOptions.QueuePollSeconds), 61)]
    [InlineData(nameof(RunnerJobOptions.LeaseSeconds), 4)]
    [InlineData(nameof(RunnerJobOptions.LeaseSeconds), 3601)]
    public void Values_OutOfRange_AreRefusedByName(string property, int value)
    {
        var options = new RunnerJobOptions();
        typeof(RunnerJobOptions).GetProperty(property)!.SetValue(options, value);

        var result = Assert.Single(Check(options));

        Assert.Equal([property], result.MemberNames);
    }

    [RequiresDockerFact]
    public async Task Startup_ValuesConfigured_AreApplied()
    {
        await using var api = await RunnerApiHost.CreateAsync(
            postgres,
            ("Runner:RunJobs", "false"),
            ("Runner:MaxConcurrentJobs", "7"),
            ("Runner:QueuePollSeconds", "2"),
            ("Runner:LeaseSeconds", "30"));

        Assert.Equal(new JobQueueOptions(false, 7, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30)), api.GetRequiredService<JobQueueOptions>());
    }

    [RequiresDockerFact]
    public async Task Startup_ValueThatIsWrong_StopsTheServiceNamingTheValue()
    {
        (string Key, string Value)[] wrong = [("MaxConcurrentJobs", "0"), ("QueuePollSeconds", "61"), ("LeaseSeconds", "4"), ("RunJobs", "yes")];

        foreach (var (key, value) in wrong)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => RunnerApiHost.CreateAsync(postgres, ($"Runner:{key}", value)));

            Assert.Contains(key, error.ToString());
        }
    }
}
