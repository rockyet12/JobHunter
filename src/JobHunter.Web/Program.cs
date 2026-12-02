using System.Text.Json.Serialization;
using JobHunter.Application;
using JobHunter.Web.Composition;
using JobHunter.Web.Endpoints;
using JobHunter.Web.Storage;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------- opciones
var sourceOptions = new JobSourceOptions();
builder.Configuration.GetSection("JobSources").Bind(sourceOptions);

var searchBudget = SearchBudget.FromSeconds(
    builder.Configuration.GetValue("JobHunter:SearchTimeoutSeconds", 90));

// --------------------------------------------------------------- servicios
InfrastructureBridge.Register(builder.Services, sourceOptions, builder.Configuration);

builder.Services.AddSingleton(new ReportStorage(RepoLocations.ResolveReportsDirectory()));
builder.Services.AddSingleton(searchBudget);
builder.Services.AddSingleton(sp => new SearchRunnerFactory(
    sp,
    sp.GetRequiredService<SearchOptions>()));

builder.Services.ConfigureHttpJsonOptions(options =>
{
    // Enums legibles para la UI y para cualquiera que consuma la API a mano.
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddOpenApi();

var app = builder.Build();

// ------------------------------------------------------------- diagnóstico
foreach (var line in InfrastructureBridge.Diagnostics)
    app.Logger.LogInformation("Composición: {Message}", line);

// El almacén puede no estar disponible (SQLite bloqueado, primer arranque, agente en progreso).
// Nunca abortamos el arranque por esto: la API sigue viva y reporta el problema por endpoint.
await InfrastructureBridge.InitializeStoreAsync(app.Services, app.Logger);

// ------------------------------------------------------------------ pipeline
app.UseDefaultFiles();
app.UseStaticFiles();

// Evidencia del portfolio (capturas de proyectos) servida aparte, sólo si existe.
var evidenceDirectory = RepoLocations.ResolveEvidenceDirectory();
if (Directory.Exists(evidenceDirectory))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(evidenceDirectory),
        RequestPath = "/evidence",
        ServeUnknownFileTypes = true
    });
}

app.MapOpenApi("/openapi/{documentName}.json");
app.MapJobHunterEndpoints();

app.Run();

/// <summary>Punto de entrada expuesto para las pruebas de integración.</summary>
public partial class Program;
