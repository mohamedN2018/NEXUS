using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Service;

namespace Nexus.Tests;

public class UpdateTests
{
    static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    static string Public(ECDsa k) { var q = k.ExportParameters(false).Q; return Convert.ToBase64String([.. q.X!, .. q.Y!]); }
    static byte[] Signed(object content, ECDsa? by = null, Func<byte[], byte[]>? change = null)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(content);
        var signature = (by ?? Key).SignData(data, HashAlgorithmName.SHA256);
        return JsonSerializer.SerializeToUtf8Bytes(new { data = Convert.ToBase64String(change?.Invoke(data) ?? data), signature = Convert.ToBase64String(signature) });
    }
    static object Content(string version = "1.2.3", string file = "NEXUS-Setup.exe", long size = 1000) => new { version, file, size, sha256 = new string('A', 64) };

    [Fact]
    public void Accepts_only_what_the_publisher_signed()
    {
        Assert.Equal(new UpdateManifest("1.2.3", "NEXUS-Setup.exe", 1000, new string('A', 64)), UpdateManifest.Read(Signed(Content()), Public(Key)));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Null(UpdateManifest.Read(Signed(Content(), other), Public(Key)));
        Assert.Null(UpdateManifest.Read(Signed(Content(), change: d => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(d).Replace("1.2.3", "1.2.4"))), Public(Key)));
        Assert.Null(UpdateManifest.Read(Signed(Content()))); // Not the key of the publisher.
        Assert.Equal(64, Convert.FromBase64String(UpdateManifest.PublicKey).Length);
    }

    [Fact]
    public void Refuses_a_signed_text_that_makes_no_sense()
    {
        foreach (var bad in new[] { Content(file: @"..\evil.exe"), Content(size: 0), Content(size: long.MaxValue), Content("1.2"), Content("v1.2.3"), new { version = "1.2.3" } }) Assert.Null(UpdateManifest.Read(Signed(bad), Public(Key)));
        foreach (var bad in new[] { "", "{}", "[]", "null", "{\"data\":\"!\",\"signature\":\"!\"}", "<html>" }) Assert.Null(UpdateManifest.Read(Encoding.UTF8.GetBytes(bad), Public(Key)));
    }

    [Fact]
    public void Another_feed_is_possible_on_this_PC_only()
    {
        Assert.Equal("http://127.0.0.1:81/latest", UpdateFeed.From("http://127.0.0.1:81/").Latest.ToString());
        foreach (var no in new[] { null, "", "http://example.com/", "https://192.168.1.5/", "file:///c:/x" }) Assert.Equal("api.github.com", UpdateFeed.From(no).Latest.Host);
        Assert.Equal("https://github.com/mohamedN2018/NEXUS/releases/download/v1.2.3/NEXUS-update.json", UpdateFeed.From(null).File("1.2.3", UpdateManifest.FileName).ToString());
    }

    /// <summary>A server whose line breaks after each piece.</summary>
    static TcpListener Broken(byte[] content, int piece, List<long> asked, bool ranges = true)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await l.AcceptTcpClientAsync();
                var s = c.GetStream();
                var b = new byte[4096];
                string head = Encoding.ASCII.GetString(b, 0, await s.ReadAsync(b));
                long from = ranges && head.Split("bytes=") is [_, var r] ? long.Parse(r[..r.IndexOf('-')]) : 0;
                asked.Add(from);
                await s.WriteAsync(Encoding.ASCII.GetBytes(from > 0 ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{content.Length - 1}/{content.Length}\r\nContent-Length: {content.Length - from}\r\n\r\n" : $"HTTP/1.1 200 OK\r\nContent-Length: {content.Length}\r\n\r\n"));
                await s.WriteAsync(content.AsMemory((int)from, (int)Math.Min(piece, content.Length - from)));
            }
        });
        return l;
    }

    [Fact]
    public async Task A_broken_download_goes_on_where_it_stopped()
    {
        var content = RandomNumberGenerator.GetBytes(250_000);
        var asked = new List<long>();
        using var l = Broken(content, 100_000, asked);
        string file = Path.GetTempFileName();
        try
        {
            using var http = new HttpClient();
            long last = 0;
            await UpdateModule.DownloadAsync(http, new Uri($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}/x"), file, content.Length, n => last = n, pauseMs: 10);
            Assert.Equal(content, File.ReadAllBytes(file));
            Assert.Equal(content.Length, last);
            Assert.True(asked.Count >= 3 && asked[0] == 0 && asked[^1] > 0, string.Join(", ", asked));
            // More than was announced is refused, and a line that never delivers the rest ends in an error.
            await Assert.ThrowsAsync<NexusException>(() => UpdateModule.DownloadAsync(http, new Uri($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}/x"), file, 1000, _ => { }, pauseMs: 10));
            using var never = Broken(content, 100, [], ranges: false);
            await Assert.ThrowsAnyAsync<Exception>(() => UpdateModule.DownloadAsync(http, new Uri($"http://127.0.0.1:{((IPEndPoint)never.LocalEndpoint).Port}/x"), file, content.Length, _ => { }, tries: 3, pauseMs: 10));
        }
        finally { File.Delete(file); }
    }
}
