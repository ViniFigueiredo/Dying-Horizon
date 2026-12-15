using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DyingHorizon.Server.Config;
using DyingHorizon.Shared.Protocol;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DyingHorizon.Server.Tests;

public sealed class PwaStaticHostingTests
{
    private sealed class PwaTempFixture : IDisposable
    {
        public string RootDir { get; }
        public byte[] RawPwaJsBytes { get; }
        public byte[] CompressedPwaJsBrBytes { get; }
        public byte[] CompressedPwaCssGzBytes { get; }
        public byte[] CompressedWasmBrBytes { get; }

        public PwaTempFixture()
        {
            RootDir = Path.Combine(Path.GetTempPath(), $"dh-pwa-test-{Guid.NewGuid():N}");
            string buildDir = Path.Combine(RootDir, "Build");
            string iconsDir = Path.Combine(RootDir, "icons");
            Directory.CreateDirectory(buildDir);
            Directory.CreateDirectory(iconsDir);

            File.WriteAllText(
                Path.Combine(RootDir, "index.html"),
                "<!doctype html><html><head><title>Dying Horizon PWA</title></head><body>OK</body></html>");

            File.WriteAllText(
                Path.Combine(RootDir, "sw.js"),
                "const CACHE_VERSION = 'dh-pwa-test-v1'; self.addEventListener('fetch', () => {});");

            File.WriteAllText(
                Path.Combine(RootDir, "manifest.webmanifest"),
                "{\"name\":\"Dying Horizon\",\"short_name\":\"DyingHorizon\",\"display\":\"fullscreen\"}");

            File.WriteAllText(Path.Combine(RootDir, ".gitkeep"), string.Empty);

            RawPwaJsBytes = Encoding.UTF8.GetBytes("console.log('dying-horizon-pwa-raw');");
            CompressedPwaJsBrBytes = CompressBrotli(Encoding.UTF8.GetBytes("console.log('dying-horizon-pwa-br');"));
            File.WriteAllBytes(Path.Combine(RootDir, "pwa.js"), RawPwaJsBytes);
            File.WriteAllBytes(Path.Combine(RootDir, "pwa.js.br"), CompressedPwaJsBrBytes);

            byte[] rawCss = Encoding.UTF8.GetBytes("body { background: #0b1520; }");
            CompressedPwaCssGzBytes = CompressGzip(rawCss);
            File.WriteAllBytes(Path.Combine(RootDir, "pwa.css"), rawCss);
            File.WriteAllBytes(Path.Combine(RootDir, "pwa.css.gz"), CompressedPwaCssGzBytes);

            CompressedWasmBrBytes = CompressBrotli(new byte[] { 0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00 });
            File.WriteAllBytes(Path.Combine(buildDir, "abc12345.wasm.br"), CompressedWasmBrBytes);
            File.WriteAllBytes(Path.Combine(buildDir, "abc12345.wasm.gz"), CompressGzip(new byte[] { 0x00, 0x61, 0x73, 0x6D }));
            File.WriteAllBytes(Path.Combine(buildDir, "abc12345.data.br"), CompressBrotli(Encoding.UTF8.GetBytes("UNITY_DATA")));
            File.WriteAllBytes(Path.Combine(buildDir, "abc12345.framework.js.br"), CompressBrotli(Encoding.UTF8.GetBytes("function unityFramework(){}")));
            File.WriteAllBytes(Path.Combine(buildDir, "abc12345.symbols.json.br"), CompressBrotli(Encoding.UTF8.GetBytes("{\"symbols\":[]}")));
            File.WriteAllText(Path.Combine(buildDir, "app.loader.js"), "function createUnityInstance(){}");

            // Minimal PNG signature bytes.
            File.WriteAllBytes(Path.Combine(iconsDir, "icon-192.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        }

        private static byte[] CompressBrotli(byte[] input)
        {
            using var ms = new MemoryStream();
            using (var brotli = new BrotliStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                brotli.Write(input, 0, input.Length);
            }

            return ms.ToArray();
        }

        private static byte[] CompressGzip(byte[] input)
        {
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(input, 0, input.Length);
            }

            return ms.ToArray();
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDir))
                {
                    Directory.Delete(RootDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp fixture directory.
            }
        }
    }

    private static HttpClient CreateRawHttpClient(Uri baseUri)
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.None
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = baseUri
        };
    }

    [Fact]
    public async Task UnityPrecompressedBundles_ReturnExactMimeEncodingAndImmutableCache()
    {
        using var fixture = new PwaTempFixture();
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.PwaRootPath = fixture.RootDir;
        });

        using HttpClient http = CreateRawHttpClient(server.HttpBaseUri);

        HttpResponseMessage wasmResp = await http.GetAsync("/Build/abc12345.wasm.br");
        Assert.Equal(HttpStatusCode.OK, wasmResp.StatusCode);
        Assert.Equal("application/wasm", wasmResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("br", wasmResp.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", wasmResp.Headers.Vary);
        string wasmCache = wasmResp.Headers.CacheControl?.ToString() ?? string.Empty;
        Assert.Contains("public", wasmCache);
        Assert.Contains("max-age=31536000", wasmCache);
        Assert.Contains("immutable", wasmCache);
        Assert.Equal("nosniff", Assert.Single(wasmResp.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("strict-origin-when-cross-origin", Assert.Single(wasmResp.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("/", Assert.Single(wasmResp.Headers.GetValues("Service-Worker-Allowed")));
        Assert.Equal(fixture.CompressedWasmBrBytes, await wasmResp.Content.ReadAsByteArrayAsync());

        HttpResponseMessage dataResp = await http.GetAsync("/Build/abc12345.data.br");
        Assert.Equal(HttpStatusCode.OK, dataResp.StatusCode);
        Assert.Equal("application/octet-stream", dataResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("br", dataResp.Content.Headers.ContentEncoding);
        Assert.Contains("immutable", dataResp.Headers.CacheControl?.ToString() ?? string.Empty);

        HttpResponseMessage fwResp = await http.GetAsync("/Build/abc12345.framework.js.br");
        Assert.Equal(HttpStatusCode.OK, fwResp.StatusCode);
        Assert.Equal("application/javascript", fwResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("br", fwResp.Content.Headers.ContentEncoding);
        Assert.Contains("immutable", fwResp.Headers.CacheControl?.ToString() ?? string.Empty);

        HttpResponseMessage symResp = await http.GetAsync("/Build/abc12345.symbols.json.br");
        Assert.Equal(HttpStatusCode.OK, symResp.StatusCode);
        Assert.Equal("application/json", symResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("br", symResp.Content.Headers.ContentEncoding);

        HttpResponseMessage gzResp = await http.GetAsync("/Build/abc12345.wasm.gz");
        Assert.Equal(HttpStatusCode.OK, gzResp.StatusCode);
        Assert.Equal("application/wasm", gzResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("gzip", gzResp.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", gzResp.Headers.Vary);

        HttpResponseMessage loaderResp = await http.GetAsync("/Build/app.loader.js");
        Assert.Equal(HttpStatusCode.OK, loaderResp.StatusCode);
        Assert.Equal("application/javascript", loaderResp.Content.Headers.ContentType?.MediaType);
        string loaderCache = loaderResp.Headers.CacheControl?.ToString() ?? string.Empty;
        Assert.DoesNotContain("immutable", loaderCache);
        Assert.Contains("max-age=86400", loaderCache);
        Assert.Contains("stale-while-revalidate=604800", loaderCache);
    }

    [Fact]
    public async Task ServiceWorkerManifestIndexETagAndNegotiatedCompression_WorkCorrectly()
    {
        using var fixture = new PwaTempFixture();
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.PwaRootPath = fixture.RootDir;
        });

        using HttpClient http = CreateRawHttpClient(server.HttpBaseUri);

        HttpResponseMessage swResp = await http.GetAsync("/sw.js");
        Assert.Equal(HttpStatusCode.OK, swResp.StatusCode);
        Assert.Equal("application/javascript", swResp.Content.Headers.ContentType?.MediaType);
        string swCache = swResp.Headers.CacheControl?.ToString() ?? string.Empty;
        Assert.Contains("no-cache", swCache);
        Assert.Contains("no-store", swCache);
        Assert.Contains("must-revalidate", swCache);
        Assert.Equal("/", Assert.Single(swResp.Headers.GetValues("Service-Worker-Allowed")));

        HttpResponseMessage manifestResp = await http.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);
        Assert.Equal("application/manifest+json", manifestResp.Content.Headers.ContentType?.MediaType);
        string manifestCache = manifestResp.Headers.CacheControl?.ToString() ?? string.Empty;
        Assert.Contains("no-cache", manifestCache);
        Assert.NotNull(manifestResp.Headers.ETag);

        HttpResponseMessage indexResp = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
        Assert.Equal("text/html", indexResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", indexResp.Headers.CacheControl?.ToString() ?? string.Empty);
        string indexHtml = await indexResp.Content.ReadAsStringAsync();
        Assert.Contains("Dying Horizon PWA", indexHtml);
        Assert.NotNull(indexResp.Headers.ETag);
        string etag = indexResp.Headers.ETag!.Tag;

        using var conditionalReq = new HttpRequestMessage(HttpMethod.Get, "/");
        conditionalReq.Headers.TryAddWithoutValidation("If-None-Match", etag);
        HttpResponseMessage notModifiedResp = await http.SendAsync(conditionalReq);
        Assert.Equal(HttpStatusCode.NotModified, notModifiedResp.StatusCode);
        Assert.Empty(await notModifiedResp.Content.ReadAsByteArrayAsync());

        using var brReq = new HttpRequestMessage(HttpMethod.Get, "/pwa.js");
        brReq.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");
        HttpResponseMessage brResp = await http.SendAsync(brReq);
        Assert.Equal(HttpStatusCode.OK, brResp.StatusCode);
        Assert.Equal("application/javascript", brResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("br", brResp.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", brResp.Headers.Vary);
        Assert.Equal(fixture.CompressedPwaJsBrBytes, await brResp.Content.ReadAsByteArrayAsync());

        // Uncompressed fallback still advertises Vary: Accept-Encoding.
        HttpResponseMessage rawJsResp = await http.GetAsync("/pwa.js");
        Assert.Equal(HttpStatusCode.OK, rawJsResp.StatusCode);
        Assert.Empty(rawJsResp.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", rawJsResp.Headers.Vary);
        Assert.Equal(fixture.RawPwaJsBytes, await rawJsResp.Content.ReadAsByteArrayAsync());

        using var gzReq = new HttpRequestMessage(HttpMethod.Get, "/pwa.css");
        gzReq.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
        HttpResponseMessage gzCssResp = await http.SendAsync(gzReq);
        Assert.Equal(HttpStatusCode.OK, gzCssResp.StatusCode);
        Assert.Equal("text/css", gzCssResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("gzip", gzCssResp.Content.Headers.ContentEncoding);
        Assert.Equal(fixture.CompressedPwaCssGzBytes, await gzCssResp.Content.ReadAsByteArrayAsync());

        HttpResponseMessage iconResp = await http.GetAsync("/icons/icon-192.png");
        Assert.Equal(HttpStatusCode.OK, iconResp.StatusCode);
        Assert.Equal("image/png", iconResp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("max-age=86400", iconResp.Headers.CacheControl?.ToString() ?? string.Empty);
        Assert.NotNull(iconResp.Headers.ETag);
    }

    [Fact]
    public async Task PathTraversalAndDotfiles_AreRejected()
    {
        using var fixture = new PwaTempFixture();
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.PwaRootPath = fixture.RootDir;
        });

        using HttpClient http = CreateRawHttpClient(server.HttpBaseUri);

        HttpResponseMessage encodedResp = await http.GetAsync("/%2e%2e/%2e%2e/appsettings.json");
        Assert.True(
            encodedResp.StatusCode == HttpStatusCode.BadRequest || encodedResp.StatusCode == HttpStatusCode.NotFound,
            $"Expected 400 or 404 for encoded traversal, got {(int)encodedResp.StatusCode}.");

        // Send an unnormalized traversal request directly over TCP so HttpClient does not collapse "..".
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server.HttpBaseUri.Host, server.HttpBaseUri.Port);
        await using NetworkStream stream = tcp.GetStream();
        byte[] rawRequest = Encoding.ASCII.GetBytes(
            $"GET /../../appsettings.json HTTP/1.1\r\nHost: {server.HttpBaseUri.Authority}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(rawRequest);
        await stream.FlushAsync();

        using var reader = new StreamReader(stream, Encoding.ASCII);
        string? statusLine = await reader.ReadLineAsync();
        Assert.NotNull(statusLine);
        Assert.True(
            statusLine!.Contains(" 400 ") || statusLine.Contains(" 404 "),
            $"Expected HTTP 400 or 404 for raw traversal, got: {statusLine}");

        HttpResponseMessage dotfileResp = await http.GetAsync("/.gitkeep");
        Assert.Equal(HttpStatusCode.NotFound, dotfileResp.StatusCode);
    }

    [Fact]
    public async Task MissingPwaDirectory_FallsBackGracefullyWithoutCrashing()
    {
        string missingDir = Path.Combine(Path.GetTempPath(), $"dh-pwa-missing-{Guid.NewGuid():N}");
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.PwaRootPath = missingDir;
        });

        using HttpClient http = CreateRawHttpClient(server.HttpBaseUri);

        using var htmlReq = new HttpRequestMessage(HttpMethod.Get, "/");
        htmlReq.Headers.TryAddWithoutValidation("Accept", "text/html");
        HttpResponseMessage htmlResp = await http.SendAsync(htmlReq);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        Assert.Equal("text/html", htmlResp.Content.Headers.ContentType?.MediaType);
        string html = await htmlResp.Content.ReadAsStringAsync();
        Assert.Contains("/status", html);
        Assert.Contains("prepare-pwa-release", html);

        using var jsonReq = new HttpRequestMessage(HttpMethod.Get, "/");
        jsonReq.Headers.TryAddWithoutValidation("Accept", "application/json");
        HttpResponseMessage jsonResp = await http.SendAsync(jsonReq);
        Assert.Equal(HttpStatusCode.OK, jsonResp.StatusCode);
        Assert.Equal("application/json", jsonResp.Content.Headers.ContentType?.MediaType);
        using JsonDocument doc = JsonDocument.Parse(await jsonResp.Content.ReadAsStringAsync());
        Assert.Equal("pwa_not_staged", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("/status", doc.RootElement.GetProperty("endpoints").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ApiAndWebSocketEndpoints_RemainFullyFunctionalAlongsidePwaHosting()
    {
        using var fixture = new PwaTempFixture();
        await using EphemeralTestServer server = await EphemeralTestServer.StartAsync(opts =>
        {
            opts.PwaRootPath = fixture.RootDir;
            opts.AllowedOrigins = "https://play.dyinghorizon.example";
        });

        using HttpClient http = CreateRawHttpClient(server.HttpBaseUri);
        await Task.Delay(120);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/metrics")).StatusCode);

        using var statusReq = new HttpRequestMessage(HttpMethod.Get, "/status");
        statusReq.Headers.TryAddWithoutValidation("Origin", "https://play.dyinghorizon.example");
        HttpResponseMessage statusResp = await http.SendAsync(statusReq);
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        Assert.Equal(
            "https://play.dyinghorizon.example",
            Assert.Single(statusResp.Headers.GetValues("Access-Control-Allow-Origin")));

        await using var wsClient = new TestWsClient();
        await wsClient.ConnectAsync(server.WebSocketUri);
        await wsClient.SendHelloAsync("PwaPlayer");
        S2C_Welcome welcome = await wsClient.WaitForWelcomeAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ProtocolConstants.ProtocolVersion, welcome.ProtocolVersion);
        Assert.True(welcome.PlayerNetId > 0u);
    }

    [Fact]
    public void ServerOptions_ReadsPwaEnvironmentVariables()
    {
        string? prevRoot = Environment.GetEnvironmentVariable("DH_PWA_ROOT");
        string? prevOrigins = Environment.GetEnvironmentVariable("DH_ALLOWED_ORIGINS");
        try
        {
            Environment.SetEnvironmentVariable("DH_PWA_ROOT", "custom_pwa_dist");
            Environment.SetEnvironmentVariable("DH_ALLOWED_ORIGINS", "https://cdn.example.com");

            IConfiguration emptyConfig = new ConfigurationBuilder().Build();
            ServerOptions opts = ServerOptions.FromConfiguration(emptyConfig);

            Assert.Equal("custom_pwa_dist", opts.PwaRootPath);
            Assert.Equal("https://cdn.example.com", opts.AllowedOrigins);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DH_PWA_ROOT", prevRoot);
            Environment.SetEnvironmentVariable("DH_ALLOWED_ORIGINS", prevOrigins);
        }
    }
}
