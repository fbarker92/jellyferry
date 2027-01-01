using System;
using Jellyferry.FakeDebrid;

await using var server = new FakeDebridServer(
    Environment.GetEnvironmentVariable("FAKE_MEDIA") ?? "/media",
    Environment.GetEnvironmentVariable("FAKE_API_KEY") ?? "fake-key",
    "http://0.0.0.0:8080");
if (Environment.GetEnvironmentVariable("FAKE_GERMAN") == "1")
{
    server.OfferGerman();
}

await server.StartAsync();
await server.WaitAsync();
