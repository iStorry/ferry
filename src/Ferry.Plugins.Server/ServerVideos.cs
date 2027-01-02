using System.Globalization;
using System.Text.Json;
using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Settings;

namespace Ferry.Plugins.Server;

/// <summary>A video on the server, as its ffprobe describes it.</summary>
/// <param name="Duration">in seconds</param>
/// <param name="Lines">of its shorter side: 1080 for 1920 by 1080, upright or not</param>
/// <param name="AudioCodec">as ffmpeg names it; null for a video without sound</param>
public sealed record ServerVideo(double Duration, int Lines, string VideoCodec, string? AudioCodec)
{
    private static readonly int[] Steps = [1080, 720, 480, 360];

    // what Edge has no decoder for: it plays the picture and says nothing
    private static readonly HashSet<string> Silent = new(StringComparer.Ordinal) { "ac3", "eac3", "dts", "truehd", "mlp", "mp2" };

    /// <summary>The qualities smaller than it is, the largest first.</summary>
    public IReadOnlyList<int> Smaller => [.. Steps.Where(lines => lines < Lines)];

    /// <summary>What to convert it to when the window can't play it as it is: its own size, as far as that is worth converting.</summary>
    public int Playable => Math.Min(Steps[0], Lines);

    /// <summary>The window plays it without its sound.</summary>
    public bool IsSilentHere => AudioCodec is { } codec && Silent.Contains(codec);
}

/// <summary>
/// The server's videos made smaller while they play, by the ffmpeg that is on the server: over a slow line a smaller one
/// starts sooner and doesn't stop. What it makes goes straight to this PC; nothing is written on the server.
/// </summary>
/// <param name="run">runs a shell command on the server and returns what it printed</param>
/// <param name="open">starts one and returns what it prints as it does; disposing ends it</param>
public sealed class ServerVideos(Func<string, CancellationToken, Task<string>> run, Func<string, CancellationToken, Task<Stream>> open)
{
    /// <summary>The quality that keeps the picture as it is and converts only the sound.</summary>
    public const int SoundOnly = 0;

    // a login without a terminal often leaves these out of where programs are looked for
    private const string Where = "PATH=\"$PATH:/usr/local/bin:/snap/bin:$HOME/bin:$HOME/.local/bin\"; ";

    /// <summary>The server set up in the settings as they are when it is asked, with its saved login.</summary>
    public static ServerVideos For(Func<FerrySettings> settings, SecretStore secrets) => new(
        async (command, cancel) =>
        {
            await using var connection = await ServerConnection.OpenAsync(settings(), secrets, cancel);
            return await connection.RunAsync(command, cancel);
        },
        async (command, cancel) =>
        {
            await using var connection = await ServerConnection.OpenAsync(settings(), secrets, cancel);
            return await connection.OpenOutputAsync(command, "The server couldn't convert the video", cancel);
        });

    /// <summary>What a video is, for the qualities it can be had in.</summary>
    /// <exception cref="StageException">the server has no ffmpeg that can convert it, can't read it, or can't be reached; the message says which</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    public async Task<ServerVideo> LookAsync(string path, CancellationToken cancel)
    {
        var said = await run(LookCommand(path), cancel);
        var line = said.IndexOf('\n', StringComparison.Ordinal);
        return (line < 0 ? said : said[..line]).Trim() switch
        {
            "ready" => Read(said[(line + 1)..]),
            "no encoder" => throw new StageException(Stage.Server, "The server's ffmpeg can't make H.264 (it was built without libx264)."),
            _ => throw new StageException(Stage.Server, "Smaller qualities need ffmpeg on the server."),
        };
    }

    /// <summary>A video from <paramref name="from"/> seconds on, converted as it is read: MP4 in pieces, which plays as it comes.</summary>
    /// <param name="lines">of its shorter side, or <see cref="SoundOnly"/>, which begins up to a few seconds before <paramref name="from"/>,
    /// where the picture can be cut</param>
    /// <exception cref="StageException">ffmpeg failed, at the open or while it is read, or the server can't be reached</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    public Task<Stream> OpenAsync(string path, ServerVideo video, int lines, double from, CancellationToken cancel) =>
        open(ConvertCommand(path, video, lines, from), cancel);

    internal static string LookCommand(string path) =>
        Where + "if ! command -v ffmpeg >/dev/null || ! command -v ffprobe >/dev/null; then echo none; exit 0; fi; " +
        "if ! ffmpeg -hide_banner -encoders 2>/dev/null | grep -q libx264; then echo 'no encoder'; exit 0; fi; echo ready; " +
        $"ffprobe -v error -show_entries format=duration:stream=codec_type,codec_name,width,height:stream_disposition=attached_pic -of json {Input(path)}";

    internal static string ConvertCommand(string path, ServerVideo video, int lines, double from)
    {
        var start = Math.Max(0, from).ToString("0.###", CultureInfo.InvariantCulture);
        string picture;
        if (lines == SoundOnly)
        {
            picture = "-c:v copy" + (video.VideoCodec == "hevc" ? " -tag:v hvc1" : "");
        }
        else
        {
            var size = Math.Max(2, lines & ~1); // H.264 takes even sizes only
            var most = size > 720 ? 5000 : size > 480 ? 2500 : size > 360 ? 1200 : 700; // kbit/s
            var scale = AgentInstaller.Quote(string.Create(CultureInfo.InvariantCulture, $@"scale=w=if(gte(iw\,ih)\,-2\,{size}):h=if(gte(iw\,ih)\,{size}\,-2)"));
            picture = string.Create(CultureInfo.InvariantCulture,
                $"-vf {scale} -c:v libx264 -preset veryfast -crf 23 -maxrate {most}k -bufsize {most * 2}k -pix_fmt yuv420p -force_key_frames 'expr:gte(t,n_forced*2)'");
        }
        // V is the video itself, not a cover picture in the file; exec, so that ffmpeg is what ends with the connection
        return $"{Where}exec ffmpeg -nostdin -v error -ss {start} -i {Input(path)} -map 0:V:0 -map 0:a:0? -sn -dn -map_metadata -1 -map_chapters -1 {picture} " +
               "-c:a aac -ac 2 -b:a 128k -movflags empty_moov+default_base_moof -frag_duration 500000 -f mp4 pipe:1";
    }

    // "file:", so that nothing in a name is taken for an address or an option
    private static string Input(string path) => AgentInstaller.Quote("file:" + path);

    private static ServerVideo Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var streams = document.RootElement.GetProperty("streams").EnumerateArray().ToList();
            static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.GetString() : null;
            static bool IsCover(JsonElement stream) =>
                stream.TryGetProperty("disposition", out var what) && what.TryGetProperty("attached_pic", out var cover) && cover.GetInt32() == 1;
            var video = streams.Where(stream => Text(stream, "codec_type") == "video" && !IsCover(stream)).Select(stream => (JsonElement?)stream).FirstOrDefault()
                        ?? throw new StageException(Stage.Server, "The file has no video in it.");
            var audio = streams.Where(stream => Text(stream, "codec_type") == "audio").Select(stream => Text(stream, "codec_name") ?? "?").FirstOrDefault();
            if (!double.TryParse(Text(document.RootElement.GetProperty("format"), "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || duration <= 0)
                throw new StageException(Stage.Server, "The video doesn't say how long it is, so it can't be converted as it plays.");
            return new ServerVideo(duration, Math.Min(video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32()), Text(video, "codec_name") ?? "?", audio);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new StageException(Stage.Server, "The server's ffprobe gave an answer Ferry doesn't understand.", inner: e);
        }
    }
}
