using Fleetcfg.Hub;

var builder = WebApplication.CreateBuilder(args);
var app = HubApp.Build(builder, TimeProvider.System, Path.Combine("data", "status.json"));
app.Run();
