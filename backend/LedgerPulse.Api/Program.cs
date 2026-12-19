using System.Text.Json.Serialization;
using LedgerPulse.Api.Endpoints;
using LedgerPulse.Api.Services;
using LedgerPulse.Api.Hubs;
using LedgerPulse.Api.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContextFactory<LedgerDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Ledger")));
builder.Services.AddSingleton<LedgerService>();
builder.Services.AddSingleton<ReconciliationService>();
builder.Services.AddSingleton<TrafficSimulatorService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrafficSimulatorService>());
builder.Services.AddHostedService<MetricsBroadcaster>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
builder.Services.AddSignalR().AddJsonProtocol(options =>
    options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();
app.UseCors();
app.MapHub<LedgerHub>("/hubs/ledger");
app.MapLedgerEndpoints();

await DatabaseStartup.InitializeAsync(app.Services, app.Logger);
await app.RunAsync();
