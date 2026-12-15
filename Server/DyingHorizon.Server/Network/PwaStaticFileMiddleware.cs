using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DyingHorizon.Server.Config;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace DyingHorizon.Server.Network;

public sealed class PwaStaticFileMiddleware
{
    private const string CacheControlNoStore = "no-cache, no-store, must-revalidate";
    private const string CacheControlNoCache = "no-cache, must-revalidate";
    private const string CacheControlImmutable = "public, max-age=31536000, immutable";
    private const string CacheControlAppShell = "public, max-age=86400, stale-while-revalidate=604800";

    // Matches Unity NameFilesAsHashes and bundler content-hashed filenames.
    private static readonly Regex ContentHashPattern = new(
        @"(?:^[0-9a-f]{8,}\.|[._-][0-9a-f]{8,}\.)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly string[] ReservedApiPrefixes =
    {
        "/ws",
        "/healthz",
        "/readyz",
        "/status",
        "/metrics"
    };

    private readonly RequestDelegate _next;
    private readonly ServerOptions _options;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<PwaStaticFileMiddleware> _logger;

    public PwaStaticFileMiddleware(
        RequestDelegate next,
        ServerOptions options,
        IWebHostEnvironment environment,
        ILogger<PwaStaticFileMiddleware> logger)
    {
        _next = next;
        _options = options;
        _environment = environment;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint() != null || IsReservedEndpointPath(context.Request.Path))
        {
            await _next(context);
            return;
        }

        bool isGet = HttpMethods.IsGet(context.Request.Method);
        bool isHead = HttpMethods.IsHead(context.Request.Method);
        if (!isGet && !isHead)
        {
            await _next(context);
            return;
        }

        string rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;
        string rawPath = StripQueryAndFragment(rawTarget);
        string requestPath = context.Request.Path.Value ?? "/";

        if (ContainsTraversalAttempt(rawPath) || ContainsTraversalAttempt(requestPath))
        {
            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string? rootDir = ResolvePwaRootDirectory();
        bool isRootRequest = string.Equals(requestPath, "/", StringComparison.Ordinal)
            || string.Equals(requestPath, "/index.html", StringComparison.OrdinalIgnoreCase);

        if (rootDir == null || !Directory.Exists(rootDir))
        {
            if (isRootRequest)
            {
                await WriteMissingPwaFallbackAsync(context, isHead);
                return;
            }

            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string? normalizedRelative = NormalizeRelativeRequestPath(requestPath);
        if (normalizedRelative == null)
        {
            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string rootFullPath = Path.GetFullPath(rootDir);
        string rootPrefix = EnsureTrailingSeparator(rootFullPath);

        if (!TryResolveSafePath(rootFullPath, rootPrefix, normalizedRelative, out string candidatePath))
        {
            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!TrySelectServedFile(
                context.Request,
                rootPrefix,
                normalizedRelative,
                candidatePath,
                out ServedFileInfo served))
        {
            if (isRootRequest)
            {
                await WriteMissingPwaFallbackAsync(context, isHead);
                return;
            }

            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var fileInfo = new FileInfo(served.PhysicalPath);
        if (!fileInfo.Exists)
        {
            if (isRootRequest)
            {
                await WriteMissingPwaFallbackAsync(context, isHead);
                return;
            }

            ApplySecurityHeaders(context.Response);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        ApplySecurityHeaders(context.Response);

        string cacheControl = GetCacheControlHeader(served.LogicalRelativePath);
        bool isNoStore = cacheControl.Contains("no-store", StringComparison.OrdinalIgnoreCase);
        context.Response.Headers[HeaderNames.CacheControl] = cacheControl;

        if (served.VaryAcceptEncoding)
        {
            context.Response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, "Accept-Encoding");
        }

        if (!string.IsNullOrEmpty(served.ContentEncoding))
        {
            context.Response.Headers[HeaderNames.ContentEncoding] = served.ContentEncoding;
        }

        string etag = BuildETag(fileInfo, served.ContentEncoding);
        context.Response.Headers[HeaderNames.ETag] = etag;
        context.Response.Headers[HeaderNames.LastModified] =
            fileInfo.LastWriteTimeUtc.ToString("R", CultureInfo.InvariantCulture);

        if (!isNoStore && MatchesIfNoneMatch(context.Request.Headers[HeaderNames.IfNoneMatch], etag))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = served.ContentType;
        context.Response.ContentLength = fileInfo.Length;

        if (isHead)
        {
            return;
        }

        try
        {
            await context.Response.SendFileAsync(served.PhysicalPath, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // Client aborted transfer cleanly.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to stream static PWA file '{RelativePath}'.", served.LogicalRelativePath);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        }
    }

    private string? ResolvePwaRootDirectory()
    {
        string configured = _options.PwaRootPath;
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        if (Path.IsPathRooted(configured))
        {
            return Path.GetFullPath(configured);
        }

        string contentRootCandidate = Path.GetFullPath(Path.Combine(_environment.ContentRootPath, configured));
        if (HasIndexHtml(contentRootCandidate))
        {
            return contentRootCandidate;
        }

        string baseDirCandidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configured));
        if (HasIndexHtml(baseDirCandidate))
        {
            return baseDirCandidate;
        }

        if (Directory.Exists(contentRootCandidate))
        {
            return contentRootCandidate;
        }

        if (Directory.Exists(baseDirCandidate))
        {
            return baseDirCandidate;
        }

        return contentRootCandidate;
    }

    private static bool HasIndexHtml(string directory)
    {
        return Directory.Exists(directory) && File.Exists(Path.Combine(directory, "index.html"));
    }

    private static bool IsReservedEndpointPath(PathString path)
    {
        string value = path.Value ?? string.Empty;
        foreach (string prefix in ReservedApiPrefixes)
        {
            if (value.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripQueryAndFragment(string rawTarget)
    {
        if (string.IsNullOrEmpty(rawTarget))
        {
            return string.Empty;
        }

        int idx = rawTarget.IndexOfAny(new[] { '?', '#' });
        return idx >= 0 ? rawTarget[..idx] : rawTarget;
    }

    private static bool ContainsTraversalAttempt(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        if (path.Contains('\0') || path.Contains('\\'))
        {
            return true;
        }

        // Catch URL-encoded traversal or backslashes (%2e, %5c, %00).
        if (path.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%00", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (segment == "." || segment == "..")
            {
                return true;
            }
        }

        return false;
    }

    private static string? NormalizeRelativeRequestPath(string requestPath)
    {
        if (string.IsNullOrEmpty(requestPath) || requestPath == "/")
        {
            return "index.html";
        }

        string trimmed = requestPath.TrimStart('/');
        if (trimmed.EndsWith("/", StringComparison.Ordinal))
        {
            trimmed += "index.html";
        }

        // Reject dotfiles (.gitkeep, .env, .htaccess).
        string[] segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return "index.html";
        }

        foreach (string segment in segments)
        {
            if (segment.StartsWith(".", StringComparison.Ordinal))
            {
                return null;
            }
        }

        return string.Join('/', segments);
    }

    private static string EnsureTrailingSeparator(string fullPath)
    {
        return fullPath.EndsWith(Path.DirectorySeparatorChar)
            ? fullPath
            : fullPath + Path.DirectorySeparatorChar;
    }

    private static bool TryResolveSafePath(
        string rootFullPath,
        string rootPrefix,
        string normalizedRelative,
        out string candidateFullPath)
    {
        string osRelative = normalizedRelative.Replace('/', Path.DirectorySeparatorChar);
        candidateFullPath = Path.GetFullPath(Path.Combine(rootFullPath, osRelative));
        return candidateFullPath.StartsWith(rootPrefix, PathComparison);
    }

    private static bool TrySelectServedFile(
        HttpRequest request,
        string rootPrefix,
        string logicalRelativePath,
        string candidatePath,
        out ServedFileInfo served)
    {
        // Direct request for a pre-compressed .br or .gz Unity WebGL bundle.
        if (logicalRelativePath.EndsWith(".br", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(candidatePath))
            {
                string innerLogicalPath = logicalRelativePath[..^3];
                served = new ServedFileInfo(
                    PhysicalPath: candidatePath,
                    LogicalRelativePath: logicalRelativePath,
                    ContentType: GetMimeType(innerLogicalPath),
                    ContentEncoding: "br",
                    VaryAcceptEncoding: true);
                return true;
            }

            served = default;
            return false;
        }

        if (logicalRelativePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(candidatePath))
            {
                string innerLogicalPath = logicalRelativePath[..^3];
                served = new ServedFileInfo(
                    PhysicalPath: candidatePath,
                    LogicalRelativePath: logicalRelativePath,
                    ContentType: GetMimeType(innerLogicalPath),
                    ContentEncoding: "gzip",
                    VaryAcceptEncoding: true);
                return true;
            }

            served = default;
            return false;
        }

        // Transparent Accept-Encoding negotiation (.br preferred over .gz).
        string brPath = candidatePath + ".br";
        string gzPath = candidatePath + ".gz";
        bool brExists = brPath.StartsWith(rootPrefix, PathComparison) && File.Exists(brPath);
        bool gzExists = gzPath.StartsWith(rootPrefix, PathComparison) && File.Exists(gzPath);

        string acceptEncoding = request.Headers[HeaderNames.AcceptEncoding].ToString();

        if (brExists && AcceptsEncoding(acceptEncoding, "br"))
        {
            served = new ServedFileInfo(
                PhysicalPath: brPath,
                LogicalRelativePath: logicalRelativePath,
                ContentType: GetMimeType(logicalRelativePath),
                ContentEncoding: "br",
                VaryAcceptEncoding: true);
            return true;
        }

        if (gzExists && AcceptsEncoding(acceptEncoding, "gzip"))
        {
            served = new ServedFileInfo(
                PhysicalPath: gzPath,
                LogicalRelativePath: logicalRelativePath,
                ContentType: GetMimeType(logicalRelativePath),
                ContentEncoding: "gzip",
                VaryAcceptEncoding: true);
            return true;
        }

        if (File.Exists(candidatePath))
        {
            served = new ServedFileInfo(
                PhysicalPath: candidatePath,
                LogicalRelativePath: logicalRelativePath,
                ContentType: GetMimeType(logicalRelativePath),
                ContentEncoding: null,
                VaryAcceptEncoding: brExists || gzExists);
            return true;
        }

        served = default;
        return false;
    }

    internal static bool AcceptsEncoding(string acceptEncodingHeader, string encoding)
    {
        if (string.IsNullOrWhiteSpace(acceptEncodingHeader))
        {
            return false;
        }

        string[] parts = acceptEncodingHeader.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawPart in parts)
        {
            string part = rawPart.Trim();
            if (part.Length == 0)
            {
                continue;
            }

            string token = part;
            double quality = 1.0;

            int semiIdx = part.IndexOf(';');
            if (semiIdx >= 0)
            {
                token = part[..semiIdx].Trim();
                string parameters = part[(semiIdx + 1)..];
                foreach (string param in parameters.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmedParam = param.Trim();
                    if (trimmedParam.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                        && double.TryParse(
                            trimmedParam[2..].Trim(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedQ))
                    {
                        quality = parsedQ;
                    }
                }
            }

            if (token.Equals(encoding, StringComparison.OrdinalIgnoreCase))
            {
                return quality > 0.0;
            }
        }

        return false;
    }

    internal static string GetMimeType(string filePath)
    {
        if (filePath.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase))
            return "application/wasm";
        if (filePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
            return "application/javascript; charset=utf-8";
        if (filePath.EndsWith(".data", StringComparison.OrdinalIgnoreCase))
            return "application/octet-stream";
        if (filePath.EndsWith(".webmanifest", StringComparison.OrdinalIgnoreCase))
            return "application/manifest+json; charset=utf-8";
        if (filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return "application/json; charset=utf-8";
        if (filePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
            return "text/html; charset=utf-8";
        if (filePath.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            return "text/css; charset=utf-8";
        if (filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return "image/png";
        if (filePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
            return "image/jpeg";
        if (filePath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            return "image/webp";
        if (filePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return "image/svg+xml";
        if (filePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            return "image/x-icon";
        if (filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            return "text/plain; charset=utf-8";
        if (filePath.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase))
            return "font/woff2";

        return "application/octet-stream";
    }

    internal static string GetCacheControlHeader(string logicalRelativePath)
    {
        string fileName = Path.GetFileName(logicalRelativePath);

        // Never cache the service worker so updates activate immediately.
        if (fileName.Equals("sw.js", StringComparison.OrdinalIgnoreCase))
        {
            return CacheControlNoStore;
        }

        // Content-hashed bundles are safe to cache immutably.
        if (IsContentHashedFilename(fileName))
        {
            return CacheControlImmutable;
        }

        // Entry HTML, manifest, runtime config, and JSON metadata must revalidate.
        if (fileName.Equals("index.html", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("manifest.webmanifest", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("config.js", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".json.br", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
        {
            return CacheControlNoCache;
        }

        // Unhashed app-shell assets (icons, styles, scripts, loader).
        return CacheControlAppShell;
    }

    internal static bool IsContentHashedFilename(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        return ContentHashPattern.IsMatch(fileName);
    }

    private static string BuildETag(FileInfo fileInfo, string? contentEncoding)
    {
        string encTag = string.IsNullOrEmpty(contentEncoding) ? "raw" : contentEncoding;
        return $"\"{fileInfo.Length:x}-{fileInfo.LastWriteTimeUtc.Ticks:x}-{encTag}\"";
    }

    private static bool MatchesIfNoneMatch(string? ifNoneMatchHeader, string currentETag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatchHeader))
        {
            return false;
        }

        string normalizedCurrent = StripWeakPrefix(currentETag.Trim());
        string[] candidates = ifNoneMatchHeader.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawCandidate in candidates)
        {
            string candidate = rawCandidate.Trim();
            if (candidate == "*")
            {
                return true;
            }

            if (string.Equals(StripWeakPrefix(candidate), normalizedCurrent, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripWeakPrefix(string etag)
    {
        return etag.StartsWith("W/", StringComparison.OrdinalIgnoreCase)
            ? etag[2..].Trim()
            : etag;
    }

    private static void ApplySecurityHeaders(HttpResponse response)
    {
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        response.Headers["Service-Worker-Allowed"] = "/";
    }

    private async Task WriteMissingPwaFallbackAsync(HttpContext context, bool isHead)
    {
        ApplySecurityHeaders(context.Response);
        context.Response.Headers[HeaderNames.CacheControl] = CacheControlNoStore;
        context.Response.StatusCode = StatusCodes.Status200OK;

        string accept = context.Request.Headers[HeaderNames.Accept].ToString();
        bool wantsJson = accept.Contains("application/json", StringComparison.OrdinalIgnoreCase)
            && !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);

        if (wantsJson)
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            if (isHead)
            {
                return;
            }

            await context.Response.WriteAsJsonAsync(new
            {
                service = "Dying Horizon Authoritative Dedicated Server",
                status = "pwa_not_staged",
                pwaRoot = _options.PwaRootPath,
                message = "The dedicated multiplayer server is running, but no Unity WebGL PWA build was found in PwaRootPath.",
                endpoints = new
                {
                    websocket = "/ws",
                    status = "/status",
                    healthz = "/healthz",
                    readyz = "/readyz",
                    metrics = "/metrics"
                },
                howToBuildPwa = new[]
                {
                    "1. In Unity 6, run menu: DyingHorizon -> WebGL -> Build Optimized PWA (outputs to Build/WebGL).",
                    "2. Stage the PWA release: .\\Deploy\\gcp\\prepare-pwa-release.ps1 -CopyToServerWwwroot",
                    "3. Reload this page to launch the Dying Horizon WebGL PWA."
                }
            }, context.RequestAborted);
            return;
        }

        const string html = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Dying Horizon - Server Online (PWA Not Staged)</title>
              <style>
                body { font-family: monospace; background: #0b1520; color: #e2e8f0; margin: 0; padding: 2rem; line-height: 1.5; }
                .card { max-width: 720px; margin: 0 auto; background: #132234; border: 2px solid #2b4560; padding: 1.5rem; }
                h1 { color: #f59e0b; margin-top: 0; font-size: 1.35rem; }
                a { color: #38bdf8; }
                code { background: #09111a; padding: 0.15rem 0.4rem; color: #a7f3d0; }
                ul, ol { padding-left: 1.25rem; }
              </style>
            </head>
            <body>
              <main class="card">
                <h1>Dying Horizon - Dedicated Server Online</h1>
                <p>The authoritative multiplayer server is running, but the Unity WebGL PWA bundle is not staged in <code>wwwroot/</code> yet.</p>
                <h2>Live Server Endpoints</h2>
                <ul>
                  <li><a href="/status">/status</a> - World telemetry (seed, chunks, players, tick latency)</li>
                  <li><a href="/healthz">/healthz</a> - Liveness probe</li>
                  <li><a href="/readyz">/readyz</a> - Readiness probe</li>
                  <li><a href="/metrics">/metrics</a> - Prometheus metrics</li>
                  <li><code>/ws</code> - Authoritative binary WebSocket gameplay endpoint</li>
                </ul>
                <h2>How to Build &amp; Stage the WebGL PWA</h2>
                <ol>
                  <li>In Unity 6, run <code>DyingHorizon &rarr; WebGL &rarr; Build Optimized PWA</code> (outputs to <code>Build/WebGL</code>).</li>
                  <li>Run <code>.\Deploy\gcp\prepare-pwa-release.ps1 -CopyToServerWwwroot</code> (or <code>./Deploy/gcp/prepare-pwa-release.sh --copy-to-wwwroot</code>).</li>
                  <li>Refresh this URL to play directly in your mobile or desktop browser.</li>
                </ol>
              </main>
            </body>
            </html>
            """;

        byte[] payload = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength = payload.Length;
        if (!isHead)
        {
            await context.Response.Body.WriteAsync(payload, context.RequestAborted);
        }
    }

    private readonly record struct ServedFileInfo(
        string PhysicalPath,
        string LogicalRelativePath,
        string ContentType,
        string? ContentEncoding,
        bool VaryAcceptEncoding);
}
