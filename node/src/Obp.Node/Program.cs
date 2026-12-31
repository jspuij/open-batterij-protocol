using Obp.Node;
using Obp.Node.Api;
using Obp.Node.Storage;

// Beheeropdrachten: obp-node token nieuw <device_id> | token lezer <naam> | pin | installatie …
if (args.Length >= 1 && args[0] is "token" or "pin" or "installatie")
{
    return Cli.Run(args);
}

var builder = WebApplication.CreateBuilder(args);
var options = ObpOptions.From(builder.Configuration);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new RecordStore(options.DataDir, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(_ => new TokenStore(options.DataDir));
builder.WebHost.ConfigureObpKestrel(options);

var app = builder.Build();
app.MapObp();
app.Run();
return 0;

public partial class Program;
