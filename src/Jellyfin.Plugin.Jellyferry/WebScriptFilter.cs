using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Adds the plugin's script to the page of Jellyfin's web client, as it is sent. The files on disk stay as they are.
/// </summary>
public class WebScriptFilter : IStartupFilter
{
    private const string Script = "<script defer src=\"../Jellyferry/Web/menu.js\"></script>";

    private readonly Func<bool> _isEnabled;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebScriptFilter"/> class.
    /// </summary>
    /// <param name="isEnabled">Reads whether the script is wanted.</param>
    public WebScriptFilter(Func<bool> isEnabled) => _isEnabled = isEnabled;

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.Use(AddScriptAsync);
            next(app);
        };

    private async Task AddScriptAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var isPage = path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase);
        if (!isPage || !HttpMethods.IsGet(context.Request.Method) || !_isEnabled())
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // Always ask for the whole page as plain text, never for a cached or partial one.
        var headers = context.Request.Headers;
        headers.Remove("If-None-Match");
        headers.Remove("If-Modified-Since");
        headers.Remove("Range");
        headers.Remove("Accept-Encoding");

        var body = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = body;
        }

        var content = buffer.ToArray();
        if (context.Response.StatusCode == StatusCodes.Status200OK && context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            var page = Encoding.UTF8.GetString(content);
            // Before the client's own scripts, so it sees their connection to the server.
            var start = page.IndexOf("<script", StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                content = Encoding.UTF8.GetBytes(page.Insert(start, Script));
                context.Response.Headers.Remove("ETag");
                context.Response.Headers.Remove("Last-Modified");
                context.Response.ContentLength = content.Length;
            }
        }

        await body.WriteAsync(content, context.RequestAborted).ConfigureAwait(false);
    }
}
