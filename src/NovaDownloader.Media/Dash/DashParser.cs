using System.Xml.Linq;

namespace NovaDownloader.Media.Dash;

public sealed record DashRepresentation(
    string Id,
    string ContentType,
    long Bandwidth,
    int Width,
    int Height,
    string? Codecs,
    string? InitUrl,
    List<string> SegmentUrls,
    string? DirectBaseUrl);

public sealed record DashManifest(
    string BaseUrl,
    TimeSpan? Duration,
    List<DashRepresentation> VideoRepresentations,
    List<DashRepresentation> AudioRepresentations);

/// <summary>
/// Parses MPEG-DASH (.mpd) manifests supporting BaseURL, SegmentList,
/// and SegmentTemplate ($RepresentationID$, $Number$, $Bandwidth$).
/// </summary>
public sealed class DashParser
{
    public DashManifest Parse(string mpdXml, string manifestUrl)
    {
        var doc = XDocument.Parse(mpdXml);
        var root = doc.Root ?? throw new InvalidDataException("Invalid MPD document: missing root element.");
        var ns = root.Name.Namespace;

        var mpdBase = ResolveBaseUrl(manifestUrl, root.Element(ns + "BaseURL")?.Value);
        TimeSpan? totalDuration = ParseIsoDuration(root.Attribute("mediaPresentationDuration")?.Value);

        var videos = new List<DashRepresentation>();
        var audios = new List<DashRepresentation>();

        foreach (var period in root.Elements(ns + "Period"))
        {
            var periodBase = ResolveBaseUrl(mpdBase, period.Element(ns + "BaseURL")?.Value);
            var periodDur = ParseIsoDuration(period.Attribute("duration")?.Value) ?? totalDuration;

            foreach (var adapt in period.Elements(ns + "AdaptationSet"))
            {
                var adaptBase = ResolveBaseUrl(periodBase, adapt.Element(ns + "BaseURL")?.Value);
                var adaptContentType = (adapt.Attribute("contentType")?.Value
                    ?? adapt.Attribute("mimeType")?.Value
                    ?? string.Empty).ToLowerInvariant();
                var adaptTemplate = adapt.Element(ns + "SegmentTemplate");

                foreach (var rep in adapt.Elements(ns + "Representation"))
                {
                    var repId = rep.Attribute("id")?.Value ?? Guid.NewGuid().ToString("N")[..6];
                    var repMime = (rep.Attribute("mimeType")?.Value ?? adaptContentType).ToLowerInvariant();
                    var isVideo = repMime.Contains("video") || rep.Attribute("height") != null;
                    var isAudio = !isVideo && (repMime.Contains("audio") || adaptContentType.Contains("audio"));
                    if (!isVideo && !isAudio) continue;

                    long.TryParse(rep.Attribute("bandwidth")?.Value, out var bw);
                    int.TryParse(rep.Attribute("width")?.Value, out var width);
                    int.TryParse(rep.Attribute("height")?.Value, out var height);
                    var codecs = rep.Attribute("codecs")?.Value;

                    var repBase = ResolveBaseUrl(adaptBase, rep.Element(ns + "BaseURL")?.Value);
                    string? initUrl = null;
                    var segUrls = new List<string>();
                    string? directUrl = null;

                    var template = rep.Element(ns + "SegmentTemplate") ?? adaptTemplate;
                    var segList = rep.Element(ns + "SegmentList") ?? adapt.Element(ns + "SegmentList");

                    if (template != null)
                    {
                        var initAttr = template.Attribute("initialization")?.Value;
                        if (!string.IsNullOrWhiteSpace(initAttr))
                            initUrl = ResolveRelative(repBase, ExpandTemplate(initAttr, repId, bw, 0));

                        var mediaAttr = template.Attribute("media")?.Value;
                        long.TryParse(template.Attribute("startNumber")?.Value, out var startNum);
                        if (startNum <= 0) startNum = 1;
                        long.TryParse(template.Attribute("timescale")?.Value, out var timescale);
                        if (timescale <= 0) timescale = 1;
                        long.TryParse(template.Attribute("duration")?.Value, out var segDuration);

                        var timeline = template.Element(ns + "SegmentTimeline");
                        if (timeline != null && !string.IsNullOrWhiteSpace(mediaAttr))
                        {
                            long currentTime = 0;
                            long number = startNum;
                            foreach (var s in timeline.Elements(ns + "S"))
                            {
                                if (long.TryParse(s.Attribute("t")?.Value, out var t))
                                    currentTime = t;
                                long.TryParse(s.Attribute("d")?.Value, out var d);
                                int repeat = 0;
                                if (int.TryParse(s.Attribute("r")?.Value, out var r) && r > 0)
                                    repeat = r;

                                for (int i = 0; i <= repeat; i++)
                                {
                                    var expanded = ExpandTemplate(mediaAttr, repId, bw, number, currentTime);
                                    segUrls.Add(ResolveRelative(repBase, expanded));
                                    currentTime += d;
                                    number++;
                                }
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(mediaAttr) && segDuration > 0 && periodDur.HasValue)
                        {
                            double segSec = segDuration / (double)timescale;
                            int count = Math.Max(1, (int)Math.Ceiling(periodDur.Value.TotalSeconds / segSec));
                            for (int i = 0; i < count; i++)
                            {
                                var expanded = ExpandTemplate(mediaAttr, repId, bw, startNum + i);
                                segUrls.Add(ResolveRelative(repBase, expanded));
                            }
                        }
                    }
                    else if (segList != null)
                    {
                        var init = segList.Element(ns + "Initialization")?.Attribute("sourceURL")?.Value;
                        if (!string.IsNullOrWhiteSpace(init))
                            initUrl = ResolveRelative(repBase, init);

                        foreach (var su in segList.Elements(ns + "SegmentURL"))
                        {
                            var media = su.Attribute("media")?.Value;
                            if (!string.IsNullOrWhiteSpace(media))
                                segUrls.Add(ResolveRelative(repBase, media));
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(rep.Element(ns + "BaseURL")?.Value))
                    {
                        directUrl = repBase;
                    }

                    var model = new DashRepresentation(
                        Id: repId,
                        ContentType: isVideo ? "video" : "audio",
                        Bandwidth: bw,
                        Width: width,
                        Height: height,
                        Codecs: codecs,
                        InitUrl: initUrl,
                        SegmentUrls: segUrls,
                        DirectBaseUrl: directUrl);

                    if (isVideo) videos.Add(model);
                    else audios.Add(model);
                }
            }
        }

        videos = videos.OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).ToList();
        audios = audios.OrderByDescending(a => a.Bandwidth).ToList();

        return new DashManifest(mpdBase, totalDuration, videos, audios);
    }

    private static string ExpandTemplate(string template, string repId, long bandwidth, long number, long time = 0)
    {
        return template
            .Replace("$RepresentationID$", repId)
            .Replace("$Bandwidth$", bandwidth.ToString())
            .Replace("$Number$", number.ToString())
            .Replace("$Time$", time.ToString());
    }

    private static string ResolveBaseUrl(string currentBase, string? child)
    {
        if (string.IsNullOrWhiteSpace(child)) return currentBase;
        return ResolveRelative(currentBase, child);
    }

    private static string ResolveRelative(string baseUrl, string relative)
    {
        if (Uri.TryCreate(relative, UriKind.Absolute, out var abs))
            return abs.ToString();
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) && Uri.TryCreate(b, relative, out var combined))
            return combined.ToString();
        return relative;
    }

    private static TimeSpan? ParseIsoDuration(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return null;
        try
        {
            return System.Xml.XmlConvert.ToTimeSpan(iso);
        }
        catch
        {
            return null;
        }
    }
}
