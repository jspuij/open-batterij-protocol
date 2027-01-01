using Obp.Node;
using Obp.Node.Api;
using Obp.Node.Stempels;
using Obp.Node.Storage;

// Beheeropdrachten: obp-node token nieuw <device_id> | token lezer <naam> | pin | installatie … | stempels …
if (args.Length >= 1 && args[0] is "token" or "pin" or "installatie" or "stempels")
{
    return Cli.Run(args);
}

var builder = WebApplication.CreateBuilder(args);
// Eén basis voor de dienst en de CLI (review B11): appsettings.json en ankerbestanden naast het programma. Laagste voorrang, zodat
// de omgeving, de opdrachtregel en de keuze in de datamap winnen.
builder.Configuration.Sources.Insert(0, new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
{
    Path = "appsettings.json", Optional = true, ReloadOnChange = false,
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(AppContext.BaseDirectory),
});
var options = ObpOptions.From(builder.Configuration);
// De keuze van 'stempels aan|uit' staat in de datamap en wint van de overige configuratie (§10).
builder.Configuration.AddJsonFile(Path.Combine(options.DataDir, StempelOpties.KeuzeBestand), optional: true, reloadOnChange: false);
var stempelOpties = StempelOpties.Laad(builder.Configuration, AppContext.BaseDirectory);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(stempelOpties);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new RecordStore(options.DataDir, sp.GetRequiredService<TimeProvider>()) { StempelsAan = stempelOpties.StaatAan });
builder.Services.AddSingleton(_ => new TokenStore(options.DataDir));
builder.Services.AddSingleton(_ => new TsaVerbinding(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }));
builder.Services.AddSingleton(sp => new StempelPlanner(sp.GetRequiredService<RecordStore>(), stempelOpties, sp.GetRequiredService<TsaVerbinding>(),
    sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("Obp.Stempels")));
builder.Services.AddHostedService<StempelAchtergrond>();
// Review B1: een achtergronddienst die toch faalt, stopt het knooppunt niet (de API en de opslag gaan voor).
builder.Services.Configure<HostOptions>(o => o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
builder.WebHost.ConfigureObpKestrel(options);

var app = builder.Build();
app.MapObp();
app.Run();
return 0;

public partial class Program;
