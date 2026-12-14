using VehicleVision.PleasanterTools.GoogleCalendarSync.Web;

var app = GoogleCalendarSyncApp.Create(args);
await app.RunAsync().ConfigureAwait(false);
