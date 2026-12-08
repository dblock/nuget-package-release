using System.Net.Http.Json;
using Release;

using var http = new HttpClient();
var webhook = Environment.GetEnvironmentVariable("RELEASE_WEBHOOK");

return ReleaseRunner.Run(args, Console.Out, Console.Error, message =>
{
    if (webhook is null)
    {
        Console.Error.WriteLine(message);
        return;
    }

    using var response = http.PostAsJsonAsync(webhook, new { text = message }).GetAwaiter().GetResult();
    response.EnsureSuccessStatusCode();
});
