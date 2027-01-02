using System.Net;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>The server's videos made smaller as they play: what is asked of its ffmpeg, and how the viewer reads what comes.</summary>
public sealed class ServerVideosTests
{
    private static readonly ServerVideo FullHd = new(90, 1080, "h264", "aac");

    private static ServerVideos Saying(string said) => new((_, _) => Task.FromResult(said), (_, _) => throw new InvalidOperationException());

    private static string Ready(string streams, string format = """{"duration":"90.5"}""") => $$"""ready{{"\n"}}{"streams":[{{streams}}],"format":{{format}}}""";

    [Fact]
    public async Task AVideoIsWhatFfprobeSaysWithoutItsCover()
    {
        var video = await Saying(Ready("""
            {"codec_type":"video","codec_name":"mjpeg","width":600,"height":900,"disposition":{"attached_pic":1}},
            {"codec_type":"audio","codec_name":"eac3","disposition":{"attached_pic":0}},
            {"codec_type":"video","codec_name":"hevc","width":3840,"height":2160,"disposition":{"attached_pic":0}}
            """)).LookAsync("/v.mkv", default);

        Assert.Equal(new ServerVideo(90.5, 2160, "hevc", "eac3"), video);
        Assert.Equal([1080, 720, 480, 360], video.Smaller);
        Assert.Equal(1080, video.Playable);
        Assert.True(video.IsSilentHere);
    }

    [Fact]
    public void OnlySmallerQualitiesAreOffered()
    {
        Assert.Equal([480, 360], new ServerVideo(1, 720, "h264", null).Smaller);
        Assert.Empty(new ServerVideo(1, 240, "h264", null).Smaller);
        Assert.Equal(240, new ServerVideo(1, 240, "mpeg4", null).Playable);
        Assert.False(new ServerVideo(1, 240, "mpeg4", null).IsSilentHere);
    }

    [Theory]
    [InlineData("none\n", "need ffmpeg on the server")]
    [InlineData("no encoder\n", "libx264")]
    [InlineData("ready\nnot json", "doesn't understand")]
    [InlineData("ready\n{\"streams\":[],\"format\":{}}", "no video in it")]
    [InlineData("ready\n{\"streams\":[{\"codec_type\":\"video\",\"width\":2,\"height\":2}],\"format\":{}}", "how long it is")]
    public async Task WhyThereAreNoQualitiesIsSaid(string said, string why) =>
        Assert.Contains(why, (await Assert.ThrowsAsync<StageException>(() => Saying(said).LookAsync("/v.mkv", default))).Message, StringComparison.Ordinal);

    [Fact]
    public void ANameIsNeverPartOfTheCommand()
    {
        const string Name = "/films/it's; rm -rf ~ $(x).mkv";
        const string Quoted = "'file:/films/it'\\''s; rm -rf ~ $(x).mkv'";
        Assert.EndsWith(Quoted, ServerVideos.LookCommand(Name), StringComparison.Ordinal);
        Assert.Contains($"-i {Quoted} -map", ServerVideos.ConvertCommand(Name, FullHd, 480, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void AVideoIsConvertedFromWhereItIsWantedInTheSizeAsked()
    {
        var small = ServerVideos.ConvertCommand("/v.mp4", FullHd, 480, 63.5);
        Assert.Contains("-ss 63.5 -i", small, StringComparison.Ordinal);
        Assert.Contains(@"scale=w=if(gte(iw\,ih)\,-2\,480):h=if(gte(iw\,ih)\,480\,-2)", small, StringComparison.Ordinal);
        Assert.Contains("-maxrate 1200k", small, StringComparison.Ordinal);
        Assert.Contains("-ss 0 -i", ServerVideos.ConvertCommand("/v.mp4", FullHd, 480, -3), StringComparison.Ordinal);
        Assert.Contains(@"-2\,718)", ServerVideos.ConvertCommand("/v.mp4", FullHd, 719, 0), StringComparison.Ordinal); // H.264 takes even sizes only

        var sound = ServerVideos.ConvertCommand("/v.mkv", FullHd with { VideoCodec = "hevc" }, ServerVideos.SoundOnly, 0);
        Assert.Contains("-c:v copy -tag:v hvc1 -c:a aac", sound, StringComparison.Ordinal);
        Assert.DoesNotContain("libx264 -preset", sound, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheViewerReadsAConvertedVideoToItsEndOrHearsThatItBrokeOff()
    {
        var data = new byte[300_000];
        new Random(1).NextBytes(data);
        var asked = new List<(int, double)>();
        await using var relay = new MediaRelay();
        using var http = new HttpClient();
        Uri Serve(Func<Stream> open) => relay.ServeConverted("a film.mkv", (quality, at, _) =>
        {
            asked.Add((quality, at));
            return Task.FromResult(open());
        });

        var whole = Serve(() => new MemoryStream(data));
        using var answer = await http.GetAsync($"{whole}?q=480&at=63.25");
        Assert.Equal("video/mp4", answer.Content.Headers.ContentType?.MediaType);
        Assert.Equal(data, await answer.Content.ReadAsByteArrayAsync());
        Assert.Equal([(480, 63.25)], asked);

        // what can't begin is an error, and what breaks off isn't taken for its end
        using var never = await http.GetAsync($"{Serve(() => new BreakingStream([]))}?q=480&at=0");
        Assert.Equal(HttpStatusCode.BadGateway, never.StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetByteArrayAsync($"{Serve(() => new BreakingStream(data))}?q=480&at=0"));
        foreach (var odd in new[] { "", "?q=480", "?q=-1&at=0", "?q=480&at=x" })
        {
            using var refused = await http.GetAsync($"{whole}{odd}");
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
    }

    /// <summary>Gives what it has, then fails as a lost connection or ffmpeg does.</summary>
    private sealed class BreakingStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default) =>
            await base.ReadAsync(destination, cancellationToken) is > 0 and var read ? read : throw new StageException(Stage.Transfer, "it broke off");
    }
}
