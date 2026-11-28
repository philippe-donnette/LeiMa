using LeiMa.Common.AspNetCore;
using LeiMa.Runner.Api;
using LeiMa.Runner.Infrastructure;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddLeiMaDefaults();
builder.Services.AddRunnerInfrastructure();
builder.Services.AddValidatedOptions<RunnerLimitsOptions>(builder.Configuration, RunnerLimitsOptions.SectionName);
builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<RunnerLimitsOptions>>().Value.ToLimits());

var app = builder.Build();

app.UseLeiMaDefaults();

app.Run();
