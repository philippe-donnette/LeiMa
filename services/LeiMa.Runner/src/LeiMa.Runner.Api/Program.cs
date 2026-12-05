using LeiMa.Common.AspNetCore;
using LeiMa.Runner.Api;
using LeiMa.Runner.Application.Jobs;
using LeiMa.Runner.Infrastructure;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddLeiMaDefaults();
builder.Services.AddRunnerInfrastructure();
builder.Services.AddValidatedOptions<RunnerLimitsOptions>(builder.Configuration, RunnerLimitsOptions.SectionName);
builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<RunnerLimitsOptions>>().Value.ToLimits());
builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<RunnerLimitsOptions>>().Value.ToJobListLimits());
builder.Services.AddScoped<CreateJob>();
builder.Services.AddScoped<GetJob>();
builder.Services.AddScoped<ListJobs>();
builder.Services.AddScoped<DeleteJob>();

var app = builder.Build();

app.UseLeiMaDefaults();
app.MapJobEndpoints();

app.Run();

/// <summary>The entry point of the Runner Api; public so that integration tests can start the service.</summary>
public partial class Program;
