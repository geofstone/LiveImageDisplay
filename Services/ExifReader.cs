using System.Text;

namespace LiveImageDisplay.Services;

/// <summary>Display metadata read from a photo's EXIF.</summary>
public sealed class ImageInfo
{
    /// <summary>EXIF orientation (1 = normal). Values 1..8; see the EXIF spec.</summary>
    public int Orientation { get; set; } = 1;

    public string? CameraModel { get; set; }
    public string? LensModel { get; set; }
    public string? Iso { get; set; }
    public string? Aperture { get; set; }      // e.g. "f/2.8"
    public string? Shutter { get; set; }        // e.g. "1/250 s"
    public string? FocalLength { get; set; }    // e.g. "50 mm"

    /// <summary>Internal: distinguishes "orientation explicitly read" from the default.</summary>
    internal bool OrientationSet;

    /// <summary>Internal: camera Make, merged into <see cref="CameraModel"/> at the end.</summary>
    internal string? Make;

    public bool HasExposure =>
        Iso is not null || Aperture is not null || Shutter is not null || FocalLength is not null;
    public bool HasAny => HasExposure || CameraModel is not null || LensModel is not null;
}

/// <summary>
/// A small, dependency-free EXIF/TIFF reader. It pulls just the fields we
/// display (orientation + the shooting basics) from:
///   • JPEG files — the APP1 "Exif" segment.
///   • Canon CR3 — the ISO-BMFF <c>CMT1</c> (IFD0: orientation, make/model) and
///     <c>CMT2</c> (Exif IFD: exposure/ISO/focal/lens) boxes.
///   • TIFF-based RAW (CR2/NEF/ARW/DNG/ORF/PEF…) — the leading TIFF IFD.
///
/// Everything is best-effort: malformed or missing metadata simply yields empty
/// fields rather than throwing. Multiple sources are merged with first-writer-
/// wins, so the authoritative container value is kept over a preview's copy.
/// </summary>
public static class ExifReader
{
    // EXIF / TIFF tag ids.
    private const int TagMake = 0x010F;
    private const int TagModel = 0x0110;
    private const int TagOrientation = 0x0112;
    private const int TagExifIfd = 0x8769;
    private const int TagExposureTime = 0x829A;
    private const int TagFNumber = 0x829D;
    private const int TagIso = 0x8827;
    private const int TagFocalLength = 0x920A;
    private const int TagLensModel = 0xA434;

    /// <summary>
    /// Reads display metadata for a file we're about to show.
    /// </summary>
    /// <param name="bytes">The whole file's bytes.</param>
    /// <param name="kind">JPEG vs RAW (chooses where EXIF lives).</param>
    /// <param name="extension">Lower-case file extension (".cr3", ".nef", …).</param>
    /// <param name="previewStart">For RAW: offset of the embedded preview JPEG.</param>
    /// <param name="previewLength">For RAW: length of the embedded preview JPEG.</param>
    public static ImageInfo ReadForDisplay(byte[] bytes, DisplayKind kind, string extension,
        int previewStart = 0, int previewLength = 0)
    {
        var info = new ImageInfo();
        try
        {
            if (kind == DisplayKind.Jpeg)
            {
                ParseJpegApp1(bytes, 0, bytes.Length, info);
            }
            else if (kind == DisplayKind.RawPreview)
            {
                if (extension == ".cr3")
                    ParseCr3(bytes, info);
                else if (StartsWithTiffHeader(bytes))
                    ParseTiff(bytes, 0, bytes.Length, info);

                // Supplement anything still missing from the preview's own EXIF.
                if (previewLength > 0)
                    ParseJpegApp1(bytes, previewStart, previewStart + previewLength, info);
            }
        }
        catch
        {
            // metadata is best-effort — never let it break display
        }
        // Combine make + model into a single friendly camera name.
        info.CameraModel = CombineCamera(info.CameraModel, info.Make);
        return info;
    }

    // ------------------------------------------------------------------ //
    //  JPEG: locate the APP1 "Exif\0\0" segment, then parse its TIFF block.
    // ------------------------------------------------------------------ //
    private static void ParseJpegApp1(byte[] b, int start, int end, ImageInfo info)
    {
        if (start < 0 || start + 4 > end) return;
        if (b[start] != 0xFF || b[start + 1] != 0xD8) return; // not a JPEG

        var p = start + 2;
        while (p + 4 <= end)
        {
            if (b[p] != 0xFF) { p++; continue; }
            var marker = b[p + 1];
            if (marker == 0xFF) { p++; continue; }
            if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 ||
                (marker >= 0xD0 && marker <= 0xD7)) { p += 2; continue; }

            var segLen = (b[p + 2] << 8) | b[p + 3];
            if (segLen < 2) return;

            if (marker == 0xE1 && p + 10 <= end &&
                b[p + 4] == (byte)'E' && b[p + 5] == (byte)'x' &&
                b[p + 6] == (byte)'i' && b[p + 7] == (byte)'f' &&
                b[p + 8] == 0 && b[p + 9] == 0)
            {
                ParseTiff(b, p + 10, Math.Min(end, p + 2 + segLen), info);
                return;
            }

            if (marker == 0xDA) return; // start of scan — no more headers
            p += 2 + segLen;
        }
    }

    // ------------------------------------------------------------------ //
    //  CR3: find the CMT1 / CMT2 boxes; their payloads are TIFF blocks.
    // ------------------------------------------------------------------ //
    private static void ParseCr3(byte[] b, ImageInfo info)
    {
        // CMT1 = IFD0 (orientation, make, model); CMT2 = Exif IFD (exposure).
        // Parse CMT1 first so its orientation/model win.
        var cmt1 = FindBox(b, "CMT1");
        if (cmt1 >= 0) ParseTiff(b, cmt1, b.Length, info);
        var cmt2 = FindBox(b, "CMT2");
        if (cmt2 >= 0) ParseTiff(b, cmt2, b.Length, info);
    }

    /// <summary>
    /// Finds the byte offset just AFTER a 4-char ISO-BMFF box type, validating
    /// that a TIFF header follows (guards against the literal bytes appearing in
    /// image data). Returns the TIFF offset, or -1.
    /// </summary>
    private static int FindBox(byte[] b, string fourCc)
    {
        var a = (byte)fourCc[0];
        var c = (byte)fourCc[1];
        var d = (byte)fourCc[2];
        var e = (byte)fourCc[3];
        for (var i = 0; i < b.Length - 6; i++)
        {
            if (b[i] == a && b[i + 1] == c && b[i + 2] == d && b[i + 3] == e)
            {
                var tiff = i + 4;
                if (IsTiffHeader(b, tiff)) return tiff;
            }
        }
        return -1;
    }

    private static bool StartsWithTiffHeader(byte[] b) => IsTiffHeader(b, 0);

    private static bool IsTiffHeader(byte[] b, int o)
    {
        if (o + 4 > b.Length) return false;
        var le = b[o] == 0x49 && b[o + 1] == 0x49; // "II"
        var be = b[o] == 0x4D && b[o + 1] == 0x4D; // "MM"
        if (!le && !be) return false;
        var magic = le ? (b[o + 2] | b[o + 3] << 8) : (b[o + 2] << 8 | b[o + 3]);
        return magic == 42;
    }

    // ------------------------------------------------------------------ //
    //  TIFF IFD walking
    // ------------------------------------------------------------------ //
    private static void ParseTiff(byte[] b, int tiff, int limit, ImageInfo info)
    {
        if (!IsTiffHeader(b, tiff)) return;
        var le = b[tiff] == 0x49;
        var ifd0 = (int)U32(b, tiff + 4, le);
        ReadIfd(b, tiff, tiff + ifd0, le, limit, info, depth: 0);
    }

    private static void ReadIfd(byte[] b, int tiff, int p, bool le, int limit, ImageInfo info, int depth)
    {
        if (depth > 3 || p < 0 || p + 2 > limit) return;
        int n = U16(b, p, le);
        p += 2;
        for (var i = 0; i < n && p + 12 <= limit; i++, p += 12)
        {
            int tag = U16(b, p, le);
            int type = U16(b, p + 2, le);
            var count = U32(b, p + 4, le);
            var valOff = p + 8; // 4-byte value-or-offset field

            switch (tag)
            {
                case TagOrientation:
                    if (!info.OrientationSet)
                    {
                        int o = U16(b, valOff, le);
                        if (o is >= 1 and <= 8) { info.Orientation = o; info.OrientationSet = true; }
                    }
                    break;
                case TagMake:
                    info.Make ??= ReadAscii(b, tiff, valOff, type, count, limit);
                    break;
                case TagModel:
                    info.CameraModel ??= ReadAscii(b, tiff, valOff, type, count, limit);
                    break;
                case TagLensModel:
                    info.LensModel ??= ReadAscii(b, tiff, valOff, type, count, limit);
                    break;
                case TagExifIfd:
                    ReadIfd(b, tiff, tiff + (int)U32(b, valOff, le), le, limit, info, depth + 1);
                    break;
                case TagExposureTime:
                    info.Shutter ??= FormatShutter(ReadRational(b, tiff, valOff, le, limit));
                    break;
                case TagFNumber:
                    info.Aperture ??= FormatAperture(ReadRational(b, tiff, valOff, le, limit));
                    break;
                case TagIso:
                    info.Iso ??= FormatIso(type == 4 ? U32(b, valOff, le) : U16(b, valOff, le));
                    break;
                case TagFocalLength:
                    info.FocalLength ??= FormatFocal(ReadRational(b, tiff, valOff, le, limit));
                    break;
            }
        }
    }

    // ------------------------------------------------------------------ //
    //  Value readers + formatting
    // ------------------------------------------------------------------ //
    private static (uint num, uint den)? ReadRational(byte[] b, int tiff, int valOff, bool le, int limit)
    {
        var off = tiff + (int)U32(b, valOff, le);
        if (off < 0 || off + 8 > limit) return null;
        return (U32(b, off, le), U32(b, off + 4, le));
    }

    private static string? ReadAscii(byte[] b, int tiff, int valOff, int type, uint count, int limit)
    {
        if (type != 2 || count == 0) return null;
        int len = (int)count;
        int dataOff = len <= 4 ? valOff : tiff + (int)U32(b, valOff, le: b[tiff] == 0x49);
        if (dataOff < 0 || dataOff + len > limit) return null;
        // Drop the trailing NUL(s) and trim.
        var s = Encoding.ASCII.GetString(b, dataOff, len).TrimEnd('\0', ' ').Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static string? FormatShutter((uint num, uint den)? r)
    {
        if (r is null || r.Value.den == 0) return null;
        double t = (double)r.Value.num / r.Value.den;
        if (t <= 0) return null;
        return t >= 1 ? $"{t:0.#} s" : $"1/{Math.Round(r.Value.den / (double)r.Value.num)} s";
    }

    private static string? FormatAperture((uint num, uint den)? r)
    {
        if (r is null || r.Value.den == 0) return null;
        return $"f/{(double)r.Value.num / r.Value.den:0.#}";
    }

    private static string? FormatFocal((uint num, uint den)? r)
    {
        if (r is null || r.Value.den == 0) return null;
        return $"{(double)r.Value.num / r.Value.den:0.#} mm";
    }

    private static string FormatIso(uint iso) => $"ISO {iso}";

    private static string? CombineCamera(string? model, string? make)
    {
        if (string.IsNullOrWhiteSpace(model)) return string.IsNullOrWhiteSpace(make) ? null : make;
        if (string.IsNullOrWhiteSpace(make)) return model;
        // Canon already includes "Canon" in the model; avoid "Canon Canon EOS …".
        return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
    }

    private static ushort U16(byte[] b, int o, bool le) =>
        le ? (ushort)(b[o] | b[o + 1] << 8) : (ushort)(b[o] << 8 | b[o + 1]);

    private static uint U32(byte[] b, int o, bool le) =>
        le ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24)
           : (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
}
