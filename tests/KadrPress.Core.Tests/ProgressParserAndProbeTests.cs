using KadrPress.Core.Services;
using Xunit;

namespace KadrPress.Core.Tests;

public class ProgressParserAndProbeTests
{
    [Fact]
    public void ProgressParser_TwoPass_MapsPass1To35AndPass2To100()
    {
        var p1 = new FfmpegProgressParser(totalDurationSeconds: 10.0, passNumber: 1, totalPasses: 2);
        Assert.Null(p1.ParseLine("out_time_us=5000000"));
        Assert.Null(p1.ParseLine("speed=4.0x"));
        var r1 = p1.ParseLine("progress=continue");
        Assert.NotNull(r1);
        Assert.Equal(17.5, r1!.Percent);
        Assert.Equal(4.0, r1.SpeedMultiplier);

        var p2 = new FfmpegProgressParser(totalDurationSeconds: 10.0, passNumber: 2, totalPasses: 2);
        p2.ParseLine("out_time_us=5000000");
        var r2 = p2.ParseLine("progress=continue");
        Assert.NotNull(r2);
        Assert.Equal(67.5, r2!.Percent);

        var end = p2.ParseLine("progress=end");
        Assert.NotNull(end);
        Assert.Equal(100.0, end!.Percent);
        Assert.Equal(0.0, end.EtaSeconds);
    }

    [Fact]
    public void FfprobeParser_SkipsAttachedPic_AndDetectsHdrAndAudioStreams()
    {
        const string json = """
        {
          "format": {
            "format_name": "mov,mp4,m4a",
            "duration": "12.500",
            "bit_rate": "8000000"
          },
          "streams": [
            {
              "codec_type": "video",
              "disposition": { "attached_pic": 1 },
              "codec_name": "mjpeg",
              "width": 500,
              "height": 500
            },
            {
              "codec_type": "video",
              "disposition": { "attached_pic": 0 },
              "codec_name": "hevc",
              "width": 3840,
              "height": 2160,
              "avg_frame_rate": "60000/1001",
              "pix_fmt": "yuv420p10le",
              "color_transfer": "smpte2084",
              "color_primaries": "bt2020"
            },
            {
              "codec_type": "audio",
              "codec_name": "aac",
              "channels": 2,
              "bit_rate": "192000",
              "tags": { "language": "rus", "title": "Main Audio" }
            }
          ]
        }
        """;

        var info = FfprobeService.ParseFfprobeJson(@"C:\test\hdr.mp4", 12_500_000, json);

        Assert.Equal(3840, info.Width);
        Assert.Equal(2160, info.Height);
        Assert.Equal("hevc", info.VideoCodec);
        Assert.True(info.IsHdr);
        Assert.InRange(info.Fps, 59.9, 60.0);
        Assert.Single(info.AudioStreams);
        Assert.Equal("rus", info.AudioStreams[0].Language);
        Assert.Equal(192, info.AudioStreams[0].BitrateKbps);
    }
}
