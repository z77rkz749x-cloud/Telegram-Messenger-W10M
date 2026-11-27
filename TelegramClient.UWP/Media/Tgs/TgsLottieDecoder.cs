using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace TelegramClient.UWP.Media.Tgs
{
    public sealed class DecodedTgsAnimation
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int FrameRate { get; set; }
        public int SourceFrameRate { get; set; }
        public int FrameCount { get; set; }
        /// <summary>Premultiplied BGRA frames ready for WriteableBitmap.PixelBuffer.</summary>
        public byte[][] FramesBgra { get; set; }
        /// <summary>Straight RGBA pixels for frame 0 (ready for PNG encoding / disk thumb cache).</summary>
        public byte[] Frame0Rgba { get; set; }
    }

    /// <summary>
    /// Pure-C# Lottie (.tgs GZip JSON) decoder and anti-aliased vector rasterizer.
    /// Zero WinRT/native dependencies so it works identically on .NET Native ARM32 and WebpSelfTest.
    /// </summary>
    public static class TgsLottieDecoder
    {
        private const int Supersample = 2;
        private const float DegToRad = (float)(Math.PI / 180.0);

        public static bool IsTgs(byte[] data)
        {
            if (data == null || data.Length < 10) return false;
            // GZip magic bytes
            if (data[0] == 0x1F && data[1] == 0x8B && data[2] == 0x08) return true;
            // Raw JSON Lottie check
            int i = 0;
            while (i < data.Length && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n')) i++;
            if (i < data.Length && data[i] == (byte)'{')
            {
                string head = Encoding.UTF8.GetString(data, i, Math.Min(data.Length - i, 512));
                return head.IndexOf("\"layers\"", StringComparison.Ordinal) >= 0;
            }
            return false;
        }

        public static bool TryDecode(byte[] data, int targetSize, int maxFrames, out DecodedTgsAnimation anim)
        {
            anim = null;
            if (data == null || data.Length < 10) return false;
            if (targetSize < 16) targetSize = 16;
            if (targetSize > 256) targetSize = 256;
            if (maxFrames < 1) maxFrames = 1;
            if (maxFrames > 90) maxFrames = 90;

            try
            {
                string json = ExtractJson(data);
                if (string.IsNullOrWhiteSpace(json)) return false;

                var parser = new JsonParser(json);
                var root = parser.ParseValue() as Dictionary<string, object>;
                if (root == null) return false;

                var comp = ParseComposition(root);
                if (comp == null || comp.Width <= 0f || comp.Height <= 0f) return false;

                float ip = comp.Ip;
                float op = comp.Op;
                if (op <= ip) op = ip + 1f;
                float srcFps = comp.FrameRate > 1f ? comp.FrameRate : 30f;
                float durationFrames = op - ip;
                float durationSec = durationFrames / srcFps;

                // Target ~24 fps for smooth low-CPU W10M playback
                int targetFps = (int)Math.Round(Math.Min(srcFps, 24f));
                if (targetFps < 8) targetFps = 8;
                int count = (int)Math.Round(durationSec * targetFps);
                if (count < 1) count = 1;
                if (count > maxFrames)
                {
                    count = maxFrames;
                    targetFps = Math.Max(8, (int)Math.Round(count / Math.Max(0.1f, durationSec)));
                }

                // Preserve composition aspect ratio inside targetSize box
                int outW, outH;
                if (comp.Width >= comp.Height)
                {
                    outW = targetSize;
                    outH = Math.Max(8, (int)Math.Round(targetSize * (comp.Height / comp.Width)));
                }
                else
                {
                    outH = targetSize;
                    outW = Math.Max(8, (int)Math.Round(targetSize * (comp.Width / comp.Height)));
                }

                var framesBgra = new byte[count][];
                var ctx = new RenderContext(outW, outH, Supersample);

                for (int fi = 0; fi < count; fi++)
                {
                    float t = count == 1 ? ip : ip + (fi * (durationFrames - 0.001f)) / (count - 1);
                    ctx.ClearMain();
                    float scaleX = (outW * Supersample) / comp.Width;
                    float scaleY = (outH * Supersample) / comp.Height;
                    var rootMat = Mat2D.Scale(scaleX, scaleY);
                    RenderLayerList(comp, comp.Layers, t, rootMat, 1f, ctx, true, 0);
                    framesBgra[fi] = ctx.DownsampleToBgraPremul();
                }

                byte[] frame0Rgba = ConvertBgraPremulToStraightRgba(framesBgra[0], outW, outH);
                anim = new DecodedTgsAnimation
                {
                    Width = outW,
                    Height = outH,
                    FrameRate = targetFps,
                    SourceFrameRate = (int)Math.Round(srcFps),
                    FrameCount = count,
                    FramesBgra = framesBgra,
                    Frame0Rgba = frame0Rgba
                };
                return true;
            }
            catch
            {
                anim = null;
                return false;
            }
        }

        public static byte[] ConvertBgraPremulToStraightRgba(byte[] bgra, int width, int height)
        {
            int pixels = width * height;
            var rgba = new byte[pixels * 4];
            if (bgra == null || bgra.Length < rgba.Length) return rgba;
            for (int i = 0; i < pixels; i++)
            {
                int o = i * 4;
                byte a = bgra[o + 3];
                if (a == 0)
                {
                    continue;
                }
                if (a == 255)
                {
                    rgba[o] = bgra[o + 2];
                    rgba[o + 1] = bgra[o + 1];
                    rgba[o + 2] = bgra[o];
                    rgba[o + 3] = 255;
                }
                else
                {
                    int r = (bgra[o + 2] * 255 + (a >> 1)) / a;
                    int g = (bgra[o + 1] * 255 + (a >> 1)) / a;
                    int b = (bgra[o] * 255 + (a >> 1)) / a;
                    rgba[o] = (byte)(r > 255 ? 255 : r);
                    rgba[o + 1] = (byte)(g > 255 ? 255 : g);
                    rgba[o + 2] = (byte)(b > 255 ? 255 : b);
                    rgba[o + 3] = a;
                }
            }
            return rgba;
        }

        /// <summary>
        /// Generates a genuine GZip-compressed Lottie (.tgs) sticker for codec self-tests and Beta showcase.
        /// Variants: 0 = Animated bouncing smiling star, 1 = Rocket/plane glide, 2 = Celebration burst.
        /// </summary>
        public static byte[] CreateSampleTgsSticker(int variant = 0)
        {
            string json;
            int v = Math.Abs(variant) % 3;
            if (v == 0)
            {
                // Bouncing golden gradient star + smiling face
                json =
@"{""v"":""5.7.4"",""fr"":30,""ip"":0,""op"":45,""w"":512,""h"":512,""nm"":""star"",""layers"":[
{""ty"":4,""ind"":1,""ip"":0,""op"":45,""st"":0,""ks"":{""o"":{""a"":0,""k"":100},""r"":{""a"":1,""k"":[{""t"":0,""s"":[0],""e"":[8]},{""t"":22,""s"":[8],""e"":[-8]},{""t"":44,""s"":[-8]}]},""p"":{""a"":1,""k"":[{""t"":0,""s"":[256,280],""e"":[256,230]},{""t"":22,""s"":[256,230],""e"":[256,280]},{""t"":44,""s"":[256,280]}]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":1,""k"":[{""t"":0,""s"":[96,104],""e"":[106,96]},{""t"":22,""s"":[106,96],""e"":[96,104]},{""t"":44,""s"":[96,104]}]}},""shapes"":[{""ty"":""gr"",""it"":[
{""ty"":""sr"",""sy"":1,""pt"":{""a"":0,""k"":5},""p"":{""a"":0,""k"":[0,0]},""r"":{""a"":0,""k"":0},""ir"":{""a"":0,""k"":102},""is"":{""a"":0,""k"":25},""or"":{""a"":0,""k"":205},""os"":{""a"":0,""k"":25}},
{""ty"":""gf"",""t"":1,""s"":{""a"":0,""k"":[-160,-180]},""e"":{""a"":0,""k"":[160,180]},""g"":{""p"":2,""k"":{""a"":0,""k"":[0,1,0.88,0.22,1,1,0.52,0.04]}},""o"":{""a"":0,""k"":100}},
{""ty"":""st"",""c"":{""a"":0,""k"":[0.85,0.40,0.02,1]},""w"":{""a"":0,""k"":14},""o"":{""a"":0,""k"":100},""lc"":2,""lj"":2},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]},{""ty"":""gr"",""it"":[
{""ty"":""el"",""p"":{""a"":0,""k"":[-42,-22]},""s"":{""a"":0,""k"":[26,34]}},
{""ty"":""el"",""p"":{""a"":0,""k"":[42,-22]},""s"":{""a"":0,""k"":[26,34]}},
{""ty"":""fl"",""c"":{""a"":0,""k"":[0.18,0.12,0.05,1]},""o"":{""a"":0,""k"":100}},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]},{""ty"":""gr"",""it"":[
{""ty"":""sh"",""ks"":{""a"":0,""k"":{""c"":false,""v"":[[-46,24],[0,56],[46,24]],""i"":[[0,0],[-20,0],[0,0]],""o"":[[0,0],[20,0],[0,0]]}}},
{""ty"":""st"",""c"":{""a"":0,""k"":[0.18,0.12,0.05,1]},""w"":{""a"":0,""k"":14},""o"":{""a"":0,""k"":100},""lc"":2,""lj"":2},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]}]}]}";
            }
            else if (v == 1)
            {
                // Telegram blue circle + gliding paper plane with trim trail
                json =
@"{""v"":""5.7.4"",""fr"":30,""ip"":0,""op"":45,""w"":512,""h"":512,""nm"":""plane"",""layers"":[
{""ty"":4,""ind"":1,""ip"":0,""op"":45,""st"":0,""ks"":{""o"":{""a"":0,""k"":100},""r"":{""a"":1,""k"":[{""t"":0,""s"":[-6],""e"":[6]},{""t"":22,""s"":[6],""e"":[-6]},{""t"":44,""s"":[-6]}]},""p"":{""a"":1,""k"":[{""t"":0,""s"":[244,270],""e"":[272,240]},{""t"":22,""s"":[272,240],""e"":[244,270]},{""t"":44,""s"":[244,270]}]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]}},""shapes"":[{""ty"":""gr"",""it"":[
{""ty"":""sh"",""ks"":{""a"":0,""k"":{""c"":true,""v"":[[-130,0],[135,-105],[50,120],[-18,45]],""i"":[[0,0],[0,0],[0,0],[0,0]],""o"":[[0,0],[0,0],[0,0],[0,0]]}}},
{""ty"":""fl"",""c"":{""a"":0,""k"":[1,1,1,1]},""o"":{""a"":0,""k"":100}},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]}]},
{""ty"":4,""ind"":2,""ip"":0,""op"":45,""st"":0,""ks"":{""o"":{""a"":0,""k"":100},""r"":{""a"":0,""k"":0},""p"":{""a"":0,""k"":[256,256]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]}},""shapes"":[{""ty"":""gr"",""it"":[
{""ty"":""el"",""p"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[440,440]}},
{""ty"":""gf"",""t"":1,""s"":{""a"":0,""k"":[-200,-200]},""e"":{""a"":0,""k"":[200,200]},""g"":{""p"":2,""k"":{""a"":0,""k"":[0,0.22,0.68,0.95,1,0.10,0.52,0.85]}},""o"":{""a"":0,""k"":100}},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]}]}]}";
            }
            else
            {
                // Pulsing crimson heart + animated radial ring
                json =
@"{""v"":""5.7.4"",""fr"":30,""ip"":0,""op"":45,""w"":512,""h"":512,""nm"":""heart"",""layers"":[
{""ty"":4,""ind"":1,""ip"":0,""op"":45,""st"":0,""ks"":{""o"":{""a"":0,""k"":100},""r"":{""a"":0,""k"":0},""p"":{""a"":0,""k"":[256,268]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":1,""k"":[{""t"":0,""s"":[90,90],""e"":[112,112]},{""t"":15,""s"":[112,112],""e"":[92,92]},{""t"":30,""s"":[92,92],""e"":[108,108]},{""t"":44,""s"":[108,108]}]}},""shapes"":[{""ty"":""gr"",""it"":[
{""ty"":""sh"",""ks"":{""a"":0,""k"":{""c"":true,""v"":[[0,-70],[120,-130],[170,-10],[0,155],[-170,-10],[-120,-130]],""i"":[[-30,-50],[-55,-30],[40,-75],[85,-55],[-45,55],[-80,15]],""o"":[[30,-50],[80,15],[45,55],[-85,-55],[-40,-75],[55,-30]]}}},
{""ty"":""gf"",""t"":2,""s"":{""a"":0,""k"":[-30,-50]},""e"":{""a"":0,""k"":[180,150]},""g"":{""p"":2,""k"":{""a"":0,""k"":[0,1,0.34,0.44,1,0.82,0.08,0.22]}},""o"":{""a"":0,""k"":100}},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]}]},
{""ty"":4,""ind"":2,""ip"":0,""op"":45,""st"":0,""ks"":{""o"":{""a"":1,""k"":[{""t"":0,""s"":[85],""e"":[10]},{""t"":44,""s"":[10]}]},""r"":{""a"":0,""k"":0},""p"":{""a"":0,""k"":[256,256]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":1,""k"":[{""t"":0,""s"":[65,65],""e"":[112,112]},{""t"":44,""s"":[112,112]}]}},""shapes"":[{""ty"":""gr"",""it"":[
{""ty"":""el"",""p"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[410,410]}},
{""ty"":""tm"",""s"":{""a"":0,""k"":0},""e"":{""a"":1,""k"":[{""t"":0,""s"":[15],""e"":[100]},{""t"":36,""s"":[100]}]},""o"":{""a"":0,""k"":0}},
{""ty"":""st"",""c"":{""a"":0,""k"":[1,0.45,0.56,1]},""w"":{""a"":0,""k"":16},""o"":{""a"":0,""k"":100},""lc"":2,""lj"":2},
{""ty"":""tr"",""p"":{""a"":0,""k"":[0,0]},""a"":{""a"":0,""k"":[0,0]},""s"":{""a"":0,""k"":[100,100]},""r"":{""a"":0,""k"":0},""o"":{""a"":0,""k"":100}}
]}]}]}";
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
                {
                    gz.Write(utf8, 0, utf8.Length);
                }
                return ms.ToArray();
            }
        }

        private static string ExtractJson(byte[] data)
        {
            if (data.Length >= 3 && data[0] == 0x1F && data[1] == 0x8B)
            {
                using (var src = new MemoryStream(data))
                using (var gz = new GZipStream(src, CompressionMode.Decompress))
                using (var dst = new MemoryStream())
                {
                    byte[] buf = new byte[16384];
                    int read;
                    int total = 0;
                    const int MaxUncompressedBytes = 8 * 1024 * 1024;
                    while ((read = gz.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += read;
                        if (total > MaxUncompressedBytes) break;
                        dst.Write(buf, 0, read);
                    }
                    return Encoding.UTF8.GetString(dst.ToArray());
                }
            }
            return Encoding.UTF8.GetString(data);
        }

        #region Lottie DOM & Parsing

        private sealed class LottieComp
        {
            public float Width;
            public float Height;
            public float FrameRate;
            public float Ip;
            public float Op;
            public List<LottieLayer> Layers = new List<LottieLayer>();
            public Dictionary<string, List<LottieLayer>> Precomps = new Dictionary<string, List<LottieLayer>>(StringComparer.Ordinal);
        }

        private sealed class LottieTransform
        {
            public object Anchor;
            public object Position;
            public object Scale;
            public object Rotation;
            public object Opacity;
            public object Skew;
            public object SkewAxis;
        }

        private sealed class LottieLayer
        {
            public int Ty; // 0=precomp, 1=solid, 3=null, 4=shape
            public int Ind = -1;
            public int Parent = -1;
            public string RefId;
            public float Ip;
            public float Op;
            public float St;
            public float Sr = 1f;
            public bool Hidden;
            public int MatteMode; // tt: 1=Alpha, 2=AlphaInv
            public int TrackMatteSource; // td: 1
            public LottieTransform Ks;
            public List<Dictionary<string, object>> Shapes;
            public string SolidColorHex;
            public float SolidW;
            public float SolidH;
        }

        private static LottieComp ParseComposition(Dictionary<string, object> root)
        {
            var comp = new LottieComp
            {
                Width = (float)GetDouble(root, "w", 512.0),
                Height = (float)GetDouble(root, "h", 512.0),
                FrameRate = (float)GetDouble(root, "fr", 60.0),
                Ip = (float)GetDouble(root, "ip", 0.0),
                Op = (float)GetDouble(root, "op", 60.0)
            };

            var assets = GetArr(root, "assets");
            if (assets != null)
            {
                for (int i = 0; i < assets.Count; i++)
                {
                    var aObj = assets[i] as Dictionary<string, object>;
                    if (aObj == null) continue;
                    string id = GetString(aObj, "id");
                    var aLayers = GetArr(aObj, "layers");
                    if (!string.IsNullOrEmpty(id) && aLayers != null)
                    {
                        comp.Precomps[id] = ParseLayers(aLayers);
                    }
                }
            }

            comp.Layers = ParseLayers(GetArr(root, "layers"));
            return comp;
        }

        private static List<LottieLayer> ParseLayers(List<object> arr)
        {
            var list = new List<LottieLayer>();
            if (arr == null) return list;
            for (int i = 0; i < arr.Count; i++)
            {
                var d = arr[i] as Dictionary<string, object>;
                if (d == null) continue;
                var layer = new LottieLayer
                {
                    Ty = (int)Math.Round(GetDouble(d, "ty", -1)),
                    Ind = (int)Math.Round(GetDouble(d, "ind", -1)),
                    Parent = (int)Math.Round(GetDouble(d, "parent", -1)),
                    RefId = GetString(d, "refId"),
                    Ip = (float)GetDouble(d, "ip", 0.0),
                    Op = (float)GetDouble(d, "op", 9999.0),
                    St = (float)GetDouble(d, "st", 0.0),
                    Sr = (float)GetDouble(d, "sr", 1.0),
                    Hidden = GetBool(d, "hd", false),
                    MatteMode = (int)Math.Round(GetDouble(d, "tt", 0.0)),
                    TrackMatteSource = (int)Math.Round(GetDouble(d, "td", 0.0)),
                    Ks = ParseTransform(GetObj(d, "ks")),
                    SolidColorHex = GetString(d, "sc"),
                    SolidW = (float)GetDouble(d, "sw", 0.0),
                    SolidH = (float)GetDouble(d, "sh", 0.0)
                };
                if (layer.Sr == 0f) layer.Sr = 1f;
                var shArr = GetArr(d, "shapes");
                if (shArr != null)
                {
                    layer.Shapes = new List<Dictionary<string, object>>(shArr.Count);
                    for (int s = 0; s < shArr.Count; s++)
                    {
                        var so = shArr[s] as Dictionary<string, object>;
                        if (so != null) layer.Shapes.Add(so);
                    }
                }
                list.Add(layer);
            }
            return list;
        }

        private static LottieTransform ParseTransform(Dictionary<string, object> d)
        {
            if (d == null) return null;
            object v;
            var tr = new LottieTransform();
            if (d.TryGetValue("a", out v)) tr.Anchor = v;
            if (d.TryGetValue("p", out v)) tr.Position = v;
            if (d.TryGetValue("s", out v)) tr.Scale = v;
            if (d.TryGetValue("r", out v)) tr.Rotation = v;
            else if (d.TryGetValue("rz", out v)) tr.Rotation = v;
            if (d.TryGetValue("o", out v)) tr.Opacity = v;
            if (d.TryGetValue("sk", out v)) tr.Skew = v;
            if (d.TryGetValue("sa", out v)) tr.SkewAxis = v;
            return tr;
        }

        #endregion

        #region Rendering & Layers

        private static void RenderLayerList(LottieComp comp, List<LottieLayer> layers, float frame, Mat2D parentWorld, float parentOpacity, RenderContext ctx, bool allowMatte, int depth)
        {
            if (layers == null || layers.Count == 0 || depth > 8) return;

            Dictionary<int, LottieLayer> byInd = null;
            // Layers array is top-to-bottom: render bottom-to-top (reverse order)
            // Note: In Lottie, if layer[i] has td==1 and layer[i+1] (visually immediately below it? Wait: in AE matte source sits immediately ABOVE the matted layer -> index i is td==1, index i+1 has tt=1/2!)
            int i = layers.Count - 1;
            while (i >= 0)
            {
                var layer = layers[i];
                // If this layer has MatteMode (1 or 2) and layers[i-1] exists as matte source (or td==1):
                if (allowMatte && (layer.MatteMode == 1 || layer.MatteMode == 2) && i - 1 >= 0 && layers[i - 1].TrackMatteSource > 0)
                {
                    var matteLayer = layers[i - 1];
                    RenderMattedLayer(comp, layers, ref byInd, layer, matteLayer, frame, parentWorld, parentOpacity, ctx, depth);
                    i -= 2;
                    continue;
                }

                if (layer.TrackMatteSource <= 0)
                {
                    RenderSingleLayer(comp, layers, ref byInd, layer, frame, parentWorld, parentOpacity, ctx, depth);
                }
                i--;
            }
        }

        private static void RenderMattedLayer(LottieComp comp, List<LottieLayer> siblings, ref Dictionary<int, LottieLayer> byInd, LottieLayer fillLayer, LottieLayer matteLayer, float frame, Mat2D parentWorld, float parentOpacity, RenderContext ctx, int depth)
        {
            if (fillLayer.Hidden || frame < fillLayer.Ip || frame >= fillLayer.Op) return;
            if (matteLayer.Hidden || frame < matteLayer.Ip || frame >= matteLayer.Op)
            {
                // If AlphaInv (tt==2) and matte is not visible, fillLayer renders normally; if Alpha (tt==1), nothing is visible
                if (fillLayer.MatteMode == 2)
                    RenderSingleLayer(comp, siblings, ref byInd, fillLayer, frame, parentWorld, parentOpacity, ctx, depth);
                return;
            }

            // Render matte alpha into MatteBuf, fillLayer into ScratchBuf, composite Matte * Scratch -> Main
            byte[] savedTarget = ctx.CurrentTarget;
            ctx.ClearScratch();
            ctx.CurrentTarget = ctx.ScratchBuf;
            RenderSingleLayer(comp, siblings, ref byInd, matteLayer, frame, parentWorld, 1f, ctx, depth + 1);
            ctx.ExtractScratchAlphaToMatte(fillLayer.MatteMode == 2);

            ctx.ClearScratch();
            ctx.CurrentTarget = ctx.ScratchBuf;
            RenderSingleLayer(comp, siblings, ref byInd, fillLayer, frame, parentWorld, parentOpacity, ctx, depth + 1);

            ctx.CurrentTarget = savedTarget;
            ctx.CompositeScratchWithMatteToTarget();
        }

        private static void RenderSingleLayer(LottieComp comp, List<LottieLayer> siblings, ref Dictionary<int, LottieLayer> byInd, LottieLayer layer, float frame, Mat2D parentWorld, float parentOpacity, RenderContext ctx, int depth)
        {
            if (layer.Hidden) return;
            if (frame < layer.Ip || frame >= layer.Op) return;

            float localFrame = (frame - layer.St) / layer.Sr;
            Mat2D world = parentWorld * ResolveLayerMatrix(siblings, ref byInd, layer, frame, 0);
            float opacity = parentOpacity * (ReadScalar(layer.Ks != null ? layer.Ks.Opacity : null, frame, 100f) / 100f);
            if (opacity <= 0.005f) return;

            if (layer.Ty == 0 && !string.IsNullOrEmpty(layer.RefId))
            {
                List<LottieLayer> subLayers;
                if (comp.Precomps.TryGetValue(layer.RefId, out subLayers))
                {
                    RenderLayerList(comp, subLayers, localFrame, world, opacity, ctx, true, depth + 1);
                }
                return;
            }

            if (layer.Ty == 1)
            {
                // Solid color layer
                float sw = layer.SolidW > 0 ? layer.SolidW : comp.Width;
                float sh = layer.SolidH > 0 ? layer.SolidH : comp.Height;
                uint col = ParseHexColor(layer.SolidColorHex);
                byte ca = (byte)Math.Round(((col >> 24) & 0xFF) * opacity);
                if (ca > 0)
                {
                    var pts = new List<Pt>(4)
                    {
                        world.Transform(0, 0),
                        world.Transform(sw, 0),
                        world.Transform(sw, sh),
                        world.Transform(0, sh)
                    };
                    var paths = new List<List<Pt>>(1) { pts };
                    uint fillCol = (col & 0x00FFFFFFu) | ((uint)ca << 24);
                    ctx.FillPolygons(paths, fillCol, true);
                }
                return;
            }

            if (layer.Ty == 4 && layer.Shapes != null && layer.Shapes.Count > 0)
            {
                bool isolateLayerOpacity = opacity < 0.99f && layer.Shapes.Count > 1;
                byte[] savedTarget = ctx.CurrentTarget;
                float drawOpacity = opacity;
                if (isolateLayerOpacity && ReferenceEquals(ctx.CurrentTarget, ctx.MainBuf))
                {
                    ctx.ClearLayer();
                    ctx.CurrentTarget = ctx.LayerBuf;
                    drawOpacity = 1f;
                }

                RenderShapeItems(layer.Shapes, frame, world, drawOpacity, ctx, null);

                if (isolateLayerOpacity && ReferenceEquals(savedTarget, ctx.MainBuf))
                {
                    ctx.CurrentTarget = savedTarget;
                    ctx.CompositeLayerToMain(opacity);
                }
            }
        }

        private static Mat2D ResolveLayerMatrix(List<LottieLayer> siblings, ref Dictionary<int, LottieLayer> byInd, LottieLayer layer, float frame, int chainDepth)
        {
            Mat2D local = BuildTransformMatrix(layer.Ks, frame);
            if (layer.Parent >= 0 && chainDepth < 16)
            {
                if (byInd == null)
                {
                    byInd = new Dictionary<int, LottieLayer>(siblings.Count);
                    for (int i = 0; i < siblings.Count; i++)
                    {
                        if (siblings[i].Ind >= 0) byInd[siblings[i].Ind] = siblings[i];
                    }
                }
                LottieLayer p;
                if (byInd.TryGetValue(layer.Parent, out p))
                {
                    return ResolveLayerMatrix(siblings, ref byInd, p, frame, chainDepth + 1) * local;
                }
            }
            return local;
        }

        private sealed class LocalSubPath
        {
            public List<Pt> Points;
            public bool Closed;
        }

        private sealed class TrimOp
        {
            public float StartPct;
            public float EndPct;
            public float OffsetDeg;
            public bool Individual;
        }

        private static List<LocalSubPath> RenderShapeItems(List<Dictionary<string, object>> items, float frame, Mat2D world, float opacity, RenderContext ctx, TrimOp inheritedTrim)
        {
            if (items == null || items.Count == 0 || opacity <= 0.005f) return null;

            // Check if a transform "tr" or repeater "rp" sits at this level
            Mat2D groupMat = Mat2D.Identity;
            float groupOpacity = opacity;
            TrimOp activeTrim = inheritedTrim;
            Dictionary<string, object> repeater = null;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (GetBool(item, "hd", false)) continue;
                string ty = GetString(item, "ty");
                if (ty == "tr")
                {
                    var tr = ParseTransform(item);
                    groupMat = BuildTransformMatrix(tr, frame);
                    groupOpacity *= (ReadScalar(tr.Opacity, frame, 100f) / 100f);
                }
                else if (ty == "tm")
                {
                    activeTrim = new TrimOp
                    {
                        StartPct = ReadScalar(GetRaw(item, "s"), frame, 0f),
                        EndPct = ReadScalar(GetRaw(item, "e"), frame, 100f),
                        OffsetDeg = ReadScalar(GetRaw(item, "o"), frame, 0f),
                        Individual = ((int)Math.Round(GetDouble(item, "m", 1.0))) == 2
                    };
                }
                else if (ty == "rp")
                {
                    repeater = item;
                }
            }

            if (groupOpacity <= 0.005f) return null;

            if (repeater != null)
            {
                int copies = (int)Math.Round(ReadScalar(GetRaw(repeater, "c"), frame, 1f));
                copies = Math.Max(0, Math.Min(copies, 32));
                float copyOffset = ReadScalar(GetRaw(repeater, "o"), frame, 0f);
                var rpTrDict = GetObj(repeater, "tr");
                var rpTr = ParseTransform(rpTrDict);
                float startOp = ReadScalar(GetRaw(rpTrDict, "so"), frame, 100f) / 100f;
                float endOp = ReadScalar(GetRaw(rpTrDict, "eo"), frame, 100f) / 100f;
                Mat2D stepMat = BuildTransformMatrix(rpTr, frame);

                for (int c = copies - 1; c >= 0; c--)
                {
                    float frac = copies > 1 ? (c / (float)(copies - 1)) : 0f;
                    float copyAlpha = groupOpacity * (startOp + (endOp - startOp) * frac);
                    float n = c + copyOffset;
                    // Quick repeated transform approximation
                    Mat2D curMat = world * groupMat;
                    int steps = (int)Math.Round(n);
                    for (int k = 0; k < Math.Abs(steps); k++)
                    {
                        curMat = curMat * stepMat;
                    }
                    RenderShapeItemsBody(items, frame, curMat, copyAlpha, ctx, activeTrim);
                }
                return null;
            }

            Mat2D effectiveWorld = world * groupMat;
            var res = RenderShapeItemsBody(items, frame, effectiveWorld, groupOpacity, ctx, activeTrim);
            if (res != null && res.Count > 0)
            {
                for (int i = 0; i < res.Count; i++)
                {
                    res[i] = new LocalSubPath
                    {
                        Points = TransformPointList(res[i].Points, groupMat),
                        Closed = res[i].Closed
                    };
                }
            }
            return res;
        }

        private static List<LocalSubPath> RenderShapeItemsBody(List<Dictionary<string, object>> items, float frame, Mat2D world, float opacity, RenderContext ctx, TrimOp activeTrim)
        {
            if (opacity <= 0.005f) return null;

            float scaleEst = world.ApproxScale();
            float flatTolLocal = scaleEst > 0.001f ? Math.Max(0.15f, 0.55f / scaleEst) : 1.0f;

            // Collect geometry items and child groups, preserving painter order (items[0] on top)
            var paths = new List<LocalSubPath>();
            var paints = new List<Dictionary<string, object>>();
            var children = new List<Dictionary<string, object>>();

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (GetBool(item, "hd", false)) continue;
                string ty = GetString(item, "ty");
                if (ty == "sh" || ty == "el" || ty == "rc" || ty == "sr")
                {
                    var built = BuildGeometry(item, ty, frame, flatTolLocal);
                    if (built != null && built.Points.Count >= 2)
                        paths.Add(built);
                }
                else if (ty == "gr")
                {
                    children.Add(item);
                }
                else if (ty == "fl" || ty == "st" || ty == "gf" || ty == "gs")
                {
                    paints.Add(item);
                }
            }

            if (activeTrim != null && paths.Count > 0)
            {
                paths = ApplyTrimPaths(paths, activeTrim);
            }

            // Render paints for local paths backwards (last paint in array renders bottommost)
            if (paths.Count > 0 && paints.Count > 0)
            {
                for (int p = paints.Count - 1; p >= 0; p--)
                {
                    ExecutePaint(paints[p], paths, frame, world, opacity, ctx);
                }
            }

            // Render nested groups backwards so group[0] draws on top
            List<LocalSubPath> unconsumedChildPaths = null;
            for (int c = children.Count - 1; c >= 0; c--)
            {
                var childItems = GetArr(children[c], "it");
                if (childItems == null) continue;
                var childDicts = new List<Dictionary<string, object>>(childItems.Count);
                for (int k = 0; k < childItems.Count; k++)
                {
                    var cd = childItems[k] as Dictionary<string, object>;
                    if (cd != null) childDicts.Add(cd);
                }
                var sub = RenderShapeItems(childDicts, frame, world, opacity, ctx, activeTrim);
                if (sub != null && sub.Count > 0)
                {
                    if (unconsumedChildPaths == null) unconsumedChildPaths = new List<LocalSubPath>();
                    unconsumedChildPaths.AddRange(sub);
                }
            }

            // If this group has no paints, bubble paths + unconsumed child paths up (caller transforms by groupMat)
            if (paints.Count == 0)
            {
                if (unconsumedChildPaths != null && unconsumedChildPaths.Count > 0)
                {
                    paths.AddRange(unconsumedChildPaths);
                }
                return paths.Count > 0 ? paths : null;
            }
            if (unconsumedChildPaths != null && unconsumedChildPaths.Count > 0 && paints.Count > 0)
            {
                for (int p = paints.Count - 1; p >= 0; p--)
                {
                    ExecutePaint(paints[p], unconsumedChildPaths, frame, world, opacity, ctx);
                }
            }
            return null;
        }

        private static void ExecutePaint(Dictionary<string, object> paint, List<LocalSubPath> localPaths, float frame, Mat2D world, float opacity, RenderContext ctx)
        {
            string ty = GetString(paint, "ty");
            float paintOp = ReadScalar(GetRaw(paint, "o"), frame, 100f) / 100f;
            float a = opacity * paintOp;
            if (a <= 0.005f) return;

            if (ty == "fl")
            {
                uint c = ReadColor(GetRaw(paint, "c"), frame, a);
                if ((c >> 24) == 0) return;
                bool evenOdd = ((int)Math.Round(GetDouble(paint, "r", 1.0))) == 2;
                var polys = TransformPolys(localPaths, world, true);
                ctx.FillPolygons(polys, c, evenOdd);
            }
            else if (ty == "gf")
            {
                var grad = BuildGradientBrush(paint, frame, world, a);
                if (grad == null) return;
                bool evenOdd = ((int)Math.Round(GetDouble(paint, "r", 1.0))) == 2;
                var polys = TransformPolys(localPaths, world, true);
                ctx.FillPolygonsGradient(polys, grad, evenOdd);
            }
            else if (ty == "st" || ty == "gs")
            {
                float w = ReadScalar(GetRaw(paint, "w"), frame, 1f);
                if (w <= 0.01f) return;
                int lc = (int)Math.Round(GetDouble(paint, "lc", 1.0)); // 1=butt, 2=round, 3=square
                int lj = (int)Math.Round(GetDouble(paint, "lj", 1.0)); // 1=miter, 2=round, 3=bevel

                var strokePolys = new List<List<Pt>>();
                float halfW = w * 0.5f;
                for (int i = 0; i < localPaths.Count; i++)
                {
                    var sp = localPaths[i];
                    var expanded = ExpandStrokeToPolygon(sp.Points, sp.Closed, halfW, lc, lj);
                    if (expanded != null && expanded.Count > 0)
                    {
                        for (int e = 0; e < expanded.Count; e++)
                        {
                            var tPoly = TransformPointList(expanded[e], world);
                            if (tPoly.Count >= 3) strokePolys.Add(tPoly);
                        }
                    }
                }
                if (strokePolys.Count == 0) return;

                if (ty == "st")
                {
                    uint c = ReadColor(GetRaw(paint, "c"), frame, a);
                    if ((c >> 24) > 0) ctx.FillPolygons(strokePolys, c, false);
                }
                else
                {
                    var grad = BuildGradientBrush(paint, frame, world, a);
                    if (grad != null) ctx.FillPolygonsGradient(strokePolys, grad, false);
                }
            }
        }

        private static List<List<Pt>> TransformPolys(List<LocalSubPath> paths, Mat2D world, bool closeAll)
        {
            var res = new List<List<Pt>>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                var src = paths[i].Points;
                if (src.Count < 3) continue;
                res.Add(TransformPointList(src, world));
            }
            return res;
        }

        private static List<Pt> TransformPointList(List<Pt> src, Mat2D world)
        {
            var dst = new List<Pt>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                dst.Add(world.Transform(src[i].X, src[i].Y));
            }
            return dst;
        }

        #endregion

        #region Geometry Builders & Stroke Expander

        private static LocalSubPath BuildGeometry(Dictionary<string, object> item, string ty, float frame, float flatTol)
        {
            if (ty == "sh")
            {
                var path = ReadShapeBezier(GetRaw(item, "ks"), frame);
                if (path == null || path.Vertices.Count < 2) return null;
                var pts = FlattenBezierPath(path, flatTol);
                return new LocalSubPath { Points = pts, Closed = path.Closed };
            }
            if (ty == "el")
            {
                Pt p = ReadVec2(GetRaw(item, "p"), frame, 0f, 0f);
                Pt s = ReadVec2(GetRaw(item, "s"), frame, 0f, 0f);
                float rx = Math.Abs(s.X) * 0.5f;
                float ry = Math.Abs(s.Y) * 0.5f;
                if (rx < 0.05f && ry < 0.05f) return null;
                float rMax = Math.Max(rx, ry);
                int segs = (int)Math.Ceiling(Math.Max(16.0, Math.Min(64.0, rMax * 0.7 / Math.Max(0.25f, flatTol))));
                bool ccw = ((int)Math.Round(GetDouble(item, "d", 1.0))) == 3;
                var pts = new List<Pt>(segs);
                for (int i = 0; i < segs; i++)
                {
                    double ang = (2.0 * Math.PI * i) / segs;
                    if (ccw) ang = -ang;
                    pts.Add(new Pt(p.X + (float)Math.Cos(ang) * rx, p.Y + (float)Math.Sin(ang) * ry));
                }
                return new LocalSubPath { Points = pts, Closed = true };
            }
            if (ty == "rc")
            {
                Pt p = ReadVec2(GetRaw(item, "p"), frame, 0f, 0f);
                Pt s = ReadVec2(GetRaw(item, "s"), frame, 0f, 0f);
                float r = Math.Max(0f, ReadScalar(GetRaw(item, "r"), frame, 0f));
                float hw = Math.Abs(s.X) * 0.5f;
                float hh = Math.Abs(s.Y) * 0.5f;
                if (hw < 0.01f && hh < 0.01f) return null;
                r = Math.Min(r, Math.Min(hw, hh));
                bool ccw = ((int)Math.Round(GetDouble(item, "d", 1.0))) == 3;
                var pts = new List<Pt>(28);
                if (r < 0.25f)
                {
                    pts.Add(new Pt(p.X - hw, p.Y - hh));
                    pts.Add(new Pt(p.X + hw, p.Y - hh));
                    pts.Add(new Pt(p.X + hw, p.Y + hh));
                    pts.Add(new Pt(p.X - hw, p.Y + hh));
                }
                else
                {
                    const int CornerSegs = 6;
                    float[] cx = { p.X + hw - r, p.X + hw - r, p.X - hw + r, p.X - hw + r };
                    float[] cy = { p.Y - hh + r, p.Y + hh - r, p.Y + hh - r, p.Y - hh + r };
                    double[] startA = { -Math.PI * 0.5, 0.0, Math.PI * 0.5, Math.PI };
                    for (int c = 0; c < 4; c++)
                    {
                        for (int k = 0; k <= CornerSegs; k++)
                        {
                            double a = startA[c] + (Math.PI * 0.5 * k) / CornerSegs;
                            pts.Add(new Pt(cx[c] + (float)Math.Cos(a) * r, cy[c] + (float)Math.Sin(a) * r));
                        }
                    }
                }
                if (ccw) pts.Reverse();
                return new LocalSubPath { Points = pts, Closed = true };
            }
            if (ty == "sr")
            {
                bool isStar = ((int)Math.Round(GetDouble(item, "sy", 1.0))) == 1;
                int numPts = Math.Max(3, Math.Min(64, (int)Math.Round(ReadScalar(GetRaw(item, "pt"), frame, 5f))));
                Pt p = ReadVec2(GetRaw(item, "p"), frame, 0f, 0f);
                float rot = ReadScalar(GetRaw(item, "r"), frame, 0f) * DegToRad - (float)(Math.PI * 0.5);
                float orad = ReadScalar(GetRaw(item, "or"), frame, 50f);
                float irad = isStar ? ReadScalar(GetRaw(item, "ir"), frame, orad * 0.5f) : orad;
                float os = ReadScalar(GetRaw(item, "os"), frame, 0f) / 100f;
                float ins = isStar ? ReadScalar(GetRaw(item, "is"), frame, 0f) / 100f : 0f;
                bool ccw = ((int)Math.Round(GetDouble(item, "d", 1.0))) == 3;

                var shape = new BezierPath { Closed = true };
                int total = isStar ? numPts * 2 : numPts;
                double step = (2.0 * Math.PI) / total;
                for (int i = 0; i < total; i++)
                {
                    bool outer = !isStar || (i % 2 == 0);
                    float rad = outer ? orad : irad;
                    float rnd = outer ? os : ins;
                    double ang = rot + (ccw ? -step * i : step * i);
                    float vx = p.X + (float)Math.Cos(ang) * rad;
                    float vy = p.Y + (float)Math.Sin(ang) * rad;
                    shape.Vertices.Add(new Pt(vx, vy));
                    if (Math.Abs(rnd) > 0.001f)
                    {
                        float tLen = (float)(rad * step * 0.45 * rnd);
                        float tx = -(float)Math.Sin(ang) * tLen * (ccw ? -1f : 1f);
                        float ty_ = (float)Math.Cos(ang) * tLen * (ccw ? -1f : 1f);
                        shape.InTangents.Add(new Pt(-tx, -ty_));
                        shape.OutTangents.Add(new Pt(tx, ty_));
                    }
                    else
                    {
                        shape.InTangents.Add(new Pt(0, 0));
                        shape.OutTangents.Add(new Pt(0, 0));
                    }
                }
                var pts = FlattenBezierPath(shape, flatTol);
                return new LocalSubPath { Points = pts, Closed = true };
            }
            return null;
        }

        private sealed class BezierPath
        {
            public bool Closed;
            public List<Pt> Vertices = new List<Pt>();
            public List<Pt> InTangents = new List<Pt>();
            public List<Pt> OutTangents = new List<Pt>();
        }

        private static List<Pt> FlattenBezierPath(BezierPath path, float tol)
        {
            var pts = new List<Pt>(path.Vertices.Count * 4);
            int n = path.Vertices.Count;
            if (n < 2) return pts;

            pts.Add(path.Vertices[0]);
            int segCount = path.Closed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                int next = (i + 1) % n;
                Pt p0 = path.Vertices[i];
                Pt p3 = path.Vertices[next];
                Pt p1 = p0 + path.OutTangents[i];
                Pt p2 = p3 + path.InTangents[next];
                SubdivideCubic(p0, p1, p2, p3, tol, 0, pts);
            }
            return pts;
        }

        private static void SubdivideCubic(Pt p0, Pt p1, Pt p2, Pt p3, float tol, int depth, List<Pt> pts)
        {
            if (depth >= 6)
            {
                pts.Add(p3);
                return;
            }
            float dx = p3.X - p0.X;
            float dy = p3.Y - p0.Y;
            float lenSq = dx * dx + dy * dy;
            float d1, d2;
            if (lenSq < 1e-6f)
            {
                d1 = Math.Abs(p1.X - p0.X) + Math.Abs(p1.Y - p0.Y);
                d2 = Math.Abs(p2.X - p0.X) + Math.Abs(p2.Y - p0.Y);
            }
            else
            {
                float invLen = 1f / (float)Math.Sqrt(lenSq);
                d1 = Math.Abs((p1.X - p0.X) * dy - (p1.Y - p0.Y) * dx) * invLen;
                d2 = Math.Abs((p2.X - p0.X) * dy - (p2.Y - p0.Y) * dx) * invLen;
            }

            if (d1 + d2 <= tol)
            {
                pts.Add(p3);
                return;
            }

            Pt p01 = Pt.Mid(p0, p1);
            Pt p12 = Pt.Mid(p1, p2);
            Pt p23 = Pt.Mid(p2, p3);
            Pt p012 = Pt.Mid(p01, p12);
            Pt p123 = Pt.Mid(p12, p23);
            Pt p0123 = Pt.Mid(p012, p123);
            SubdivideCubic(p0, p01, p012, p0123, tol, depth + 1, pts);
            SubdivideCubic(p0123, p123, p23, p3, tol, depth + 1, pts);
        }

        private static List<LocalSubPath> ApplyTrimPaths(List<LocalSubPath> input, TrimOp trim)
        {
            float s = Math.Min(trim.StartPct, trim.EndPct) / 100f;
            float e = Math.Max(trim.StartPct, trim.EndPct) / 100f;
            if (e - s >= 0.9999f) return input;
            if (e - s <= 0.0001f) return new List<LocalSubPath>();

            float off = (trim.OffsetDeg / 360f);
            off = off - (float)Math.Floor(off);
            s += off;
            e += off;
            // Wrap into [0..1]
            s = s - (float)Math.Floor(s);
            e = e - (float)Math.Floor(e);

            var result = new List<LocalSubPath>();
            if (trim.Individual || input.Count == 1)
            {
                for (int i = 0; i < input.Count; i++)
                {
                    TrimSingleSubPath(input[i], s, e, result);
                }
            }
            else
            {
                float totalLen = 0f;
                var lens = new float[input.Count];
                for (int i = 0; i < input.Count; i++)
                {
                    lens[i] = ComputePathLength(input[i].Points, input[i].Closed);
                    totalLen += lens[i];
                }
                if (totalLen <= 1e-4f) return result;

                float accum = 0f;
                for (int i = 0; i < input.Count; i++)
                {
                    float segLen = lens[i];
                    if (segLen <= 1e-4f) continue;
                    float segStart = accum / totalLen;
                    float segEnd = (accum + segLen) / totalLen;
                    accum += segLen;

                    if (s <= e)
                    {
                        AddMappedSlice(input[i], segStart, segEnd, s, e, result);
                    }
                    else
                    {
                        AddMappedSlice(input[i], segStart, segEnd, s, 1f, result);
                        AddMappedSlice(input[i], segStart, segEnd, 0f, e, result);
                    }
                }
            }
            return result;
        }

        private static void AddMappedSlice(LocalSubPath sp, float segStart, float segEnd, float gStart, float gEnd, List<LocalSubPath> dst)
        {
            float lo = Math.Max(segStart, gStart);
            float hi = Math.Min(segEnd, gEnd);
            if (hi - lo <= 1e-4f) return;
            float invSpan = 1f / (segEnd - segStart);
            TrimSingleSubPath(sp, (lo - segStart) * invSpan, (hi - segStart) * invSpan, dst);
        }

        private static void TrimSingleSubPath(LocalSubPath sp, float s, float e, List<LocalSubPath> dst)
        {
            if (s <= e)
            {
                var sliced = SlicePolyline(sp.Points, sp.Closed, s, e);
                if (sliced != null && sliced.Count >= 2)
                    dst.Add(new LocalSubPath { Points = sliced, Closed = false });
            }
            else
            {
                var pA = SlicePolyline(sp.Points, sp.Closed, s, 1f);
                var pB = SlicePolyline(sp.Points, sp.Closed, 0f, e);
                if (sp.Closed && pA != null && pB != null && pA.Count >= 2 && pB.Count >= 2)
                {
                    pA.AddRange(pB);
                    dst.Add(new LocalSubPath { Points = pA, Closed = false });
                }
                else
                {
                    if (pA != null && pA.Count >= 2) dst.Add(new LocalSubPath { Points = pA, Closed = false });
                    if (pB != null && pB.Count >= 2) dst.Add(new LocalSubPath { Points = pB, Closed = false });
                }
            }
        }

        private static List<Pt> SlicePolyline(List<Pt> pts, bool closed, float f0, float f1)
        {
            int n = pts.Count;
            if (n < 2) return null;
            float total = ComputePathLength(pts, closed);
            if (total <= 1e-4f) return null;

            float dStart = f0 * total;
            float dEnd = f1 * total;
            var outPts = new List<Pt>();
            float cur = 0f;
            int segCount = closed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                Pt a = pts[i];
                Pt b = pts[(i + 1) % n];
                float seg = Pt.Dist(a, b);
                if (seg <= 1e-5f) continue;
                float next = cur + seg;

                if (next >= dStart && cur <= dEnd)
                {
                    if (outPts.Count == 0)
                    {
                        float t0 = dStart > cur ? (dStart - cur) / seg : 0f;
                        outPts.Add(Pt.Lerp(a, b, t0));
                    }
                    float t1 = dEnd < next ? (dEnd - cur) / seg : 1f;
                    outPts.Add(Pt.Lerp(a, b, t1));
                }
                cur = next;
                if (cur > dEnd) break;
            }
            return outPts;
        }

        private static float ComputePathLength(List<Pt> pts, bool closed)
        {
            float len = 0f;
            int n = pts.Count;
            int segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
                len += Pt.Dist(pts[i], pts[(i + 1) % n]);
            return len;
        }

        private static List<List<Pt>> ExpandStrokeToPolygon(List<Pt> rawPts, bool closed, float halfW, int lineCap, int lineJoin)
        {
            if (rawPts == null || rawPts.Count < 2 || halfW <= 0.01f) return null;

            // Filter near-duplicate consecutive vertices
            var pts = new List<Pt>(rawPts.Count);
            pts.Add(rawPts[0]);
            for (int i = 1; i < rawPts.Count; i++)
            {
                if (Pt.DistSq(pts[pts.Count - 1], rawPts[i]) > 1e-5f)
                    pts.Add(rawPts[i]);
            }
            if (closed && pts.Count > 2 && Pt.DistSq(pts[pts.Count - 1], pts[0]) < 1e-5f)
                pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 2) return null;

            int n = pts.Count;
            if (closed)
            {
                // Closed stroke renders as clean outer + inner offset loops (winding handles hole automatically with non-zero or even-odd!)
                var outer = new List<Pt>(n * 2);
                var inner = new List<Pt>(n * 2);
                for (int i = 0; i < n; i++)
                {
                    Pt prev = pts[(i - 1 + n) % n];
                    Pt cur = pts[i];
                    Pt next = pts[(i + 1) % n];
                    AddJoinOffset(prev, cur, next, halfW, lineJoin, outer, inner);
                }
                inner.Reverse();
                return new List<List<Pt>>(2) { outer, inner };
            }
            else
            {
                var left = new List<Pt>(n * 2);
                var right = new List<Pt>(n * 2);

                // Start cap
                Pt dir0 = Pt.Norm(pts[1] - pts[0]);
                Pt n0 = new Pt(-dir0.Y * halfW, dir0.X * halfW);
                AddCapPoints(pts[0], -dir0, n0, halfW, lineCap, true, left, right);

                for (int i = 1; i < n - 1; i++)
                {
                    AddJoinOffset(pts[i - 1], pts[i], pts[i + 1], halfW, lineJoin, left, right);
                }

                // End cap
                Pt dirEnd = Pt.Norm(pts[n - 1] - pts[n - 2]);
                Pt nEnd = new Pt(-dirEnd.Y * halfW, dirEnd.X * halfW);
                AddCapPoints(pts[n - 1], dirEnd, nEnd, halfW, lineCap, false, left, right);

                right.Reverse();
                left.AddRange(right);
                return new List<List<Pt>>(1) { left };
            }
        }

        private static void AddJoinOffset(Pt prev, Pt cur, Pt next, float halfW, int lineJoin, List<Pt> left, List<Pt> right)
        {
            Pt d1 = Pt.Norm(cur - prev);
            Pt d2 = Pt.Norm(next - cur);
            Pt n1 = new Pt(-d1.Y, d1.X);
            Pt n2 = new Pt(-d2.Y, d2.X);

            float dot = n1.X * n2.X + n1.Y * n2.Y;
            float denom = 1f + dot;
            if (denom > 0.25f && (lineJoin == 1 || lineJoin == 2))
            {
                // Smooth average normal (miter clipped cleanly at 4x)
                float mx = (n1.X + n2.X) / denom;
                float my = (n1.Y + n2.Y) / denom;
                float mLen = (float)Math.Sqrt(mx * mx + my * my);
                if (mLen <= 2.4f)
                {
                    left.Add(new Pt(cur.X + mx * halfW, cur.Y + my * halfW));
                    right.Add(new Pt(cur.X - mx * halfW, cur.Y - my * halfW));
                    return;
                }
            }

            if (lineJoin == 2) // round join
            {
                float cross = d1.X * d2.Y - d1.Y * d2.X;
                if (cross > 0.05f)
                {
                    AddArcPoints(cur, right, -n1, -n2, halfW, 4);
                    left.Add(new Pt(cur.X + (n1.X + n2.X) * 0.5f * halfW, cur.Y + (n1.Y + n2.Y) * 0.5f * halfW));
                }
                else
                {
                    AddArcPoints(cur, left, n1, n2, halfW, 4);
                    right.Add(new Pt(cur.X - (n1.X + n2.X) * 0.5f * halfW, cur.Y - (n1.Y + n2.Y) * 0.5f * halfW));
                }
                return;
            }

            // Bevel join fallback
            left.Add(new Pt(cur.X + n1.X * halfW, cur.Y + n1.Y * halfW));
            left.Add(new Pt(cur.X + n2.X * halfW, cur.Y + n2.Y * halfW));
            right.Add(new Pt(cur.X - n1.X * halfW, cur.Y - n1.Y * halfW));
            right.Add(new Pt(cur.X - n2.X * halfW, cur.Y - n2.Y * halfW));
        }

        private static void AddArcPoints(Pt center, List<Pt> list, Pt aDir, Pt bDir, float radius, int steps)
        {
            double a0 = Math.Atan2(aDir.Y, aDir.X);
            double a1 = Math.Atan2(bDir.Y, bDir.X);
            double diff = a1 - a0;
            while (diff > Math.PI) diff -= 2 * Math.PI;
            while (diff < -Math.PI) diff += 2 * Math.PI;
            for (int i = 0; i <= steps; i++)
            {
                double a = a0 + (diff * i) / steps;
                list.Add(new Pt(center.X + (float)Math.Cos(a) * radius, center.Y + (float)Math.Sin(a) * radius));
            }
        }

        private static void AddCapPoints(Pt endPt, Pt outDir, Pt leftNorm, float halfW, int cap, bool isStart, List<Pt> left, List<Pt> right)
        {
            if (cap == 3) // square
            {
                Pt ext = new Pt(endPt.X + outDir.X * halfW, endPt.Y + outDir.Y * halfW);
                left.Add(ext + leftNorm);
                right.Add(ext - leftNorm);
            }
            else if (cap == 2) // round
            {
                const int Steps = 6;
                if (isStart)
                {
                    // Arc goes from -leftNorm through outDir to +leftNorm
                    double aStart = Math.Atan2(-leftNorm.Y, -leftNorm.X);
                    double aEnd = Math.Atan2(leftNorm.Y, leftNorm.X);
                    double aMid = Math.Atan2(outDir.Y, outDir.X);
                    double stepDir = ShortestAngleStepThroughMid(aStart, aMid, aEnd);
                    for (int i = 0; i <= Steps; i++)
                    {
                        double ang = aStart + stepDir * (i / (double)Steps);
                        left.Add(new Pt(endPt.X + (float)Math.Cos(ang) * halfW, endPt.Y + (float)Math.Sin(ang) * halfW));
                    }
                    right.Add(endPt - leftNorm);
                }
                else
                {
                    // Arc goes from +leftNorm through outDir to -leftNorm
                    double aStart = Math.Atan2(leftNorm.Y, leftNorm.X);
                    double aEnd = Math.Atan2(-leftNorm.Y, -leftNorm.X);
                    double aMid = Math.Atan2(outDir.Y, outDir.X);
                    double stepDir = ShortestAngleStepThroughMid(aStart, aMid, aEnd);
                    for (int i = 0; i <= Steps; i++)
                    {
                        double ang = aStart + stepDir * (i / (double)Steps);
                        left.Add(new Pt(endPt.X + (float)Math.Cos(ang) * halfW, endPt.Y + (float)Math.Sin(ang) * halfW));
                    }
                    right.Add(endPt - leftNorm);
                }
            }
            else // butt
            {
                left.Add(endPt + leftNorm);
                right.Add(endPt - leftNorm);
            }
        }

        private static double ShortestAngleStepThroughMid(double a0, double aMid, double a1)
        {
            double dMid = aMid - a0;
            while (dMid > Math.PI) dMid -= 2 * Math.PI;
            while (dMid < -Math.PI) dMid += 2 * Math.PI;
            return dMid >= 0 ? Math.PI : -Math.PI;
        }

        #endregion

        #region Gradients

        private sealed class GradientBrush
        {
            public bool IsRadial;
            public Pt Start;
            public Pt End;
            public float RadiusSq;
            public float Radius;
            public uint[] Lut; // 128 premul BGRA? Store straight RGBA uint packed R|G|B|A
        }

        private static GradientBrush BuildGradientBrush(Dictionary<string, object> paint, float frame, Mat2D world, float alphaMul)
        {
            int gType = (int)Math.Round(GetDouble(paint, "t", 1.0));
            Pt sLocal = ReadVec2(GetRaw(paint, "s"), frame, 0f, 0f);
            Pt eLocal = ReadVec2(GetRaw(paint, "e"), frame, 100f, 100f);
            Pt sWorld = world.Transform(sLocal.X, sLocal.Y);
            Pt eWorld = world.Transform(eLocal.X, eLocal.Y);

            var gObj = GetObj(paint, "g");
            if (gObj == null) return null;
            int stopCount = (int)Math.Round(GetDouble(gObj, "p", 2.0));
            if (stopCount < 1) stopCount = 2;
            var rawArr = ReadNumberArray(GetRaw(gObj, "k"), frame);
            if (rawArr == null || rawArr.Count < 4) return null;

            int colorFloats = Math.Min(rawArr.Count, stopCount * 4);
            int actualColorStops = colorFloats / 4;
            if (actualColorStops < 1) return null;

            float[] offs = new float[actualColorStops];
            float[] rr = new float[actualColorStops];
            float[] gg = new float[actualColorStops];
            float[] bb = new float[actualColorStops];
            float[] aa = new float[actualColorStops];
            for (int i = 0; i < actualColorStops; i++)
            {
                int b = i * 4;
                offs[i] = Clamp01(rawArr[b]);
                rr[i] = Clamp01(rawArr[b + 1]);
                gg[i] = Clamp01(rawArr[b + 2]);
                bb[i] = Clamp01(rawArr[b + 3]);
                aa[i] = 1f;
            }

            // Optional opacity stops after color floats
            int opStart = stopCount * 4;
            if (rawArr.Count >= opStart + 2)
            {
                var opStops = new List<Pt>();
                for (int k = opStart; k + 1 < rawArr.Count; k += 2)
                    opStops.Add(new Pt(Clamp01(rawArr[k]), Clamp01(rawArr[k + 1])));

                if (opStops.Count > 0)
                {
                    for (int i = 0; i < actualColorStops; i++)
                        aa[i] = SampleAlphaStops(opStops, offs[i]);
                }
            }

            const int LutSize = 128;
            var lut = new uint[LutSize];
            for (int li = 0; li < LutSize; li++)
            {
                float t = li / (float)(LutSize - 1);
                int idx = 0;
                while (idx + 1 < actualColorStops && t > offs[idx + 1]) idx++;
                float r, g, b, a;
                if (idx >= actualColorStops - 1 || t <= offs[0])
                {
                    int pick = t <= offs[0] ? 0 : actualColorStops - 1;
                    r = rr[pick]; g = gg[pick]; b = bb[pick]; a = aa[pick];
                }
                else
                {
                    float span = offs[idx + 1] - offs[idx];
                    float frac = span > 1e-5f ? (t - offs[idx]) / span : 0f;
                    r = rr[idx] + (rr[idx + 1] - rr[idx]) * frac;
                    g = gg[idx] + (gg[idx + 1] - gg[idx]) * frac;
                    b = bb[idx] + (bb[idx + 1] - bb[idx]) * frac;
                    a = aa[idx] + (aa[idx + 1] - aa[idx]) * frac;
                }
                lut[li] = PackColor(r, g, b, Clamp01(a * alphaMul));
            }

            float radius = Pt.Dist(sWorld, eWorld);
            return new GradientBrush
            {
                IsRadial = gType == 2,
                Start = sWorld,
                End = eWorld,
                Radius = Math.Max(0.01f, radius),
                RadiusSq = Math.Max(0.0001f, radius * radius),
                Lut = lut
            };
        }

        private static float SampleAlphaStops(List<Pt> opStops, float t)
        {
            if (t <= opStops[0].X) return opStops[0].Y;
            for (int i = 0; i + 1 < opStops.Count; i++)
            {
                if (t <= opStops[i + 1].X)
                {
                    float span = opStops[i + 1].X - opStops[i].X;
                    float f = span > 1e-5f ? (t - opStops[i].X) / span : 0f;
                    return opStops[i].Y + (opStops[i + 1].Y - opStops[i].Y) * f;
                }
            }
            return opStops[opStops.Count - 1].Y;
        }

        #endregion

        #region Scanline Rasterizer

        private sealed class RenderContext
        {
            public readonly int OutW;
            public readonly int OutH;
            public readonly int Ss;
            public readonly int W;
            public readonly int H;
            // Buffers are premultiplied BGRA (4 bytes/px) for zero-swizzle output
            public readonly byte[] MainBuf;
            public readonly byte[] LayerBuf;
            public readonly byte[] ScratchBuf;
            public readonly byte[] MatteAlphaBuf;
            public byte[] CurrentTarget;

            private struct Edge
            {
                public float YMin;
                public float YMax;
                public float X;
                public float InvSlope;
                public int Dir;
            }

            private readonly List<Edge> _edges = new List<Edge>(256);
            private float[] _xs = new float[512];
            private int[] _dirs = new int[512];

            public RenderContext(int outW, int outH, int ss)
            {
                OutW = outW;
                OutH = outH;
                Ss = ss;
                W = outW * ss;
                H = outH * ss;
                int bytes = W * H * 4;
                MainBuf = new byte[bytes];
                LayerBuf = new byte[bytes];
                ScratchBuf = new byte[bytes];
                MatteAlphaBuf = new byte[W * H];
                CurrentTarget = MainBuf;
            }

            public void ClearMain() => Array.Clear(MainBuf, 0, MainBuf.Length);
            public void ClearLayer() => Array.Clear(LayerBuf, 0, LayerBuf.Length);
            public void ClearScratch() => Array.Clear(ScratchBuf, 0, ScratchBuf.Length);

            public void ExtractScratchAlphaToMatte(bool invert)
            {
                int count = W * H;
                if (invert)
                {
                    for (int i = 0; i < count; i++)
                        MatteAlphaBuf[i] = (byte)(255 - ScratchBuf[i * 4 + 3]);
                }
                else
                {
                    for (int i = 0; i < count; i++)
                        MatteAlphaBuf[i] = ScratchBuf[i * 4 + 3];
                }
            }

            public void CompositeScratchWithMatteToTarget()
            {
                int pixels = W * H;
                for (int i = 0; i < pixels; i++)
                {
                    byte m = MatteAlphaBuf[i];
                    if (m == 0) continue;
                    int o = i * 4;
                    byte sa = ScratchBuf[o + 3];
                    if (sa == 0) continue;

                    int sb = (ScratchBuf[o] * m + 127) / 255;
                    int sg = (ScratchBuf[o + 1] * m + 127) / 255;
                    int sr = (ScratchBuf[o + 2] * m + 127) / 255;
                    int fa = (sa * m + 127) / 255;
                    BlendPremulPixel(CurrentTarget, o, sb, sg, sr, fa);
                }
            }

            public void CompositeLayerToMain(float layerAlpha)
            {
                int alpha255 = Math.Max(0, Math.Min(255, (int)Math.Round(layerAlpha * 255f)));
                if (alpha255 == 0) return;
                int pixels = W * H;
                for (int i = 0; i < pixels; i++)
                {
                    int o = i * 4;
                    byte sa = LayerBuf[o + 3];
                    if (sa == 0) continue;
                    int sb = (LayerBuf[o] * alpha255 + 127) / 255;
                    int sg = (LayerBuf[o + 1] * alpha255 + 127) / 255;
                    int sr = (LayerBuf[o + 2] * alpha255 + 127) / 255;
                    int fa = (sa * alpha255 + 127) / 255;
                    BlendPremulPixel(MainBuf, o, sb, sg, sr, fa);
                }
            }

            public void FillPolygons(List<List<Pt>> polys, uint rgba, bool evenOdd)
            {
                BuildEdges(polys, out int minY, out int maxY);
                if (_edges.Count == 0) return;

                int sa = (int)((rgba >> 24) & 0xFF);
                if (sa == 0) return;
                int sr = (int)(((rgba & 0xFF) * sa + 127) / 255);
                int sg = (int)((((rgba >> 8) & 0xFF) * sa + 127) / 255);
                int sb = (int)((((rgba >> 16) & 0xFF) * sa + 127) / 255);

                byte[] target = CurrentTarget;
                int w = W;

                for (int y = minY; y <= maxY; y++)
                {
                    int hitCount = CollectScanlineHits(y + 0.5f);
                    if (hitCount < 2) continue;

                    if (evenOdd)
                    {
                        for (int k = 0; k + 1 < hitCount; k += 2)
                        {
                            int x0 = ClampX((int)Math.Ceiling(_xs[k] - 0.5f), w);
                            int x1 = ClampX((int)Math.Ceiling(_xs[k + 1] - 0.5f), w);
                            int rowOffset = (y * w + x0) * 4;
                            for (int x = x0; x < x1; x++)
                            {
                                BlendPremulPixel(target, rowOffset, sb, sg, sr, sa);
                                rowOffset += 4;
                            }
                        }
                    }
                    else
                    {
                        int winding = _dirs[0];
                        for (int k = 0; k + 1 < hitCount; k++)
                        {
                            if (winding != 0)
                            {
                                int x0 = ClampX((int)Math.Ceiling(_xs[k] - 0.5f), w);
                                int x1 = ClampX((int)Math.Ceiling(_xs[k + 1] - 0.5f), w);
                                int rowOffset = (y * w + x0) * 4;
                                for (int x = x0; x < x1; x++)
                                {
                                    BlendPremulPixel(target, rowOffset, sb, sg, sr, sa);
                                    rowOffset += 4;
                                }
                            }
                            winding += _dirs[k + 1];
                        }
                    }
                }
            }

            public void FillPolygonsGradient(List<List<Pt>> polys, GradientBrush grad, bool evenOdd)
            {
                BuildEdges(polys, out int minY, out int maxY);
                if (_edges.Count == 0) return;

                byte[] target = CurrentTarget;
                int w = W;
                float sx = grad.Start.X, sy = grad.Start.Y;
                float dx = grad.End.X - sx, dy = grad.End.Y - sy;
                float lenSq = dx * dx + dy * dy;
                float invLenSq = lenSq > 1e-4f ? 1f / lenSq : 0f;
                float invRad = 1f / grad.Radius;
                bool radial = grad.IsRadial;
                uint[] lut = grad.Lut;
                int lutMax = lut.Length - 1;

                for (int y = minY; y <= maxY; y++)
                {
                    int hitCount = CollectScanlineHits(y + 0.5f);
                    if (hitCount < 2) continue;

                    float py = y + 0.5f - sy;
                    if (evenOdd)
                    {
                        for (int k = 0; k + 1 < hitCount; k += 2)
                        {
                            int x0 = ClampX((int)Math.Ceiling(_xs[k] - 0.5f), w);
                            int x1 = ClampX((int)Math.Ceiling(_xs[k + 1] - 0.5f), w);
                            BlendGradientSpan(target, y, x0, x1, w, sx, py, dx, dy, invLenSq, invRad, radial, lut, lutMax);
                        }
                    }
                    else
                    {
                        int winding = _dirs[0];
                        for (int k = 0; k + 1 < hitCount; k++)
                        {
                            if (winding != 0)
                            {
                                int x0 = ClampX((int)Math.Ceiling(_xs[k] - 0.5f), w);
                                int x1 = ClampX((int)Math.Ceiling(_xs[k + 1] - 0.5f), w);
                                BlendGradientSpan(target, y, x0, x1, w, sx, py, dx, dy, invLenSq, invRad, radial, lut, lutMax);
                            }
                            winding += _dirs[k + 1];
                        }
                    }
                }
            }

            private static void BlendGradientSpan(byte[] target, int y, int x0, int x1, int w, float sx, float py, float dx, float dy, float invLenSq, float invRad, bool radial, uint[] lut, int lutMax)
            {
                int rowOffset = (y * w + x0) * 4;
                for (int x = x0; x < x1; x++)
                {
                    float px = x + 0.5f - sx;
                    float t;
                    if (radial)
                        t = (float)Math.Sqrt(px * px + py * py) * invRad;
                    else
                        t = (px * dx + py * dy) * invLenSq;

                    int li = (int)(t * lutMax + 0.5f);
                    if (li < 0) li = 0;
                    else if (li > lutMax) li = lutMax;

                    uint rgba = lut[li];
                    int sa = (int)((rgba >> 24) & 0xFF);
                    if (sa > 0)
                    {
                        int sr = (int)(((rgba & 0xFF) * sa + 127) / 255);
                        int sg = (int)((((rgba >> 8) & 0xFF) * sa + 127) / 255);
                        int sb = (int)((((rgba >> 16) & 0xFF) * sa + 127) / 255);
                        BlendPremulPixel(target, rowOffset, sb, sg, sr, sa);
                    }
                    rowOffset += 4;
                }
            }

            private void BuildEdges(List<List<Pt>> polys, out int minY, out int maxY)
            {
                _edges.Clear();
                float fMinY = H, fMaxY = -1f;

                for (int p = 0; p < polys.Count; p++)
                {
                    var poly = polys[p];
                    int n = poly.Count;
                    if (n < 3) continue;
                    for (int i = 0; i < n; i++)
                    {
                        Pt a = poly[i];
                        Pt b = poly[(i + 1) % n];
                        if (Math.Abs(a.Y - b.Y) < 1e-4f) continue;

                        Edge e;
                        if (a.Y < b.Y)
                        {
                            e.YMin = a.Y;
                            e.YMax = b.Y;
                            e.X = a.X;
                            e.InvSlope = (b.X - a.X) / (b.Y - a.Y);
                            e.Dir = 1;
                        }
                        else
                        {
                            e.YMin = b.Y;
                            e.YMax = a.Y;
                            e.X = b.X;
                            e.InvSlope = (a.X - b.X) / (a.Y - b.Y);
                            e.Dir = -1;
                        }

                        if (e.YMax <= 0f || e.YMin >= H) continue;
                        if (e.YMin < fMinY) fMinY = e.YMin;
                        if (e.YMax > fMaxY) fMaxY = e.YMax;
                        _edges.Add(e);
                    }
                }

                minY = Math.Max(0, (int)Math.Floor(fMinY));
                maxY = Math.Min(H - 1, (int)Math.Ceiling(fMaxY));
            }

            private int CollectScanlineHits(float scanY)
            {
                int count = 0;
                int cap = _xs.Length;
                for (int i = 0; i < _edges.Count; i++)
                {
                    var e = _edges[i];
                    if (scanY >= e.YMin && scanY < e.YMax)
                    {
                        if (count >= cap) break;
                        _xs[count] = e.X + (scanY - e.YMin) * e.InvSlope;
                        _dirs[count] = e.Dir;
                        count++;
                    }
                }
                if (count < 2) return count;

                // Small insertion sort (typically 2-12 hits per scanline)
                for (int i = 1; i < count; i++)
                {
                    float keyX = _xs[i];
                    int keyD = _dirs[i];
                    int j = i - 1;
                    while (j >= 0 && _xs[j] > keyX)
                    {
                        _xs[j + 1] = _xs[j];
                        _dirs[j + 1] = _dirs[j];
                        j--;
                    }
                    _xs[j + 1] = keyX;
                    _dirs[j + 1] = keyD;
                }
                return count;
            }

            private static int ClampX(int x, int w) => x < 0 ? 0 : (x > w ? w : x);

            private static void BlendPremulPixel(byte[] dst, int offset, int sb, int sg, int sr, int sa)
            {
                if (sa >= 255)
                {
                    dst[offset] = (byte)sb;
                    dst[offset + 1] = (byte)sg;
                    dst[offset + 2] = (byte)sr;
                    dst[offset + 3] = 255;
                    return;
                }
                int invA = 255 - sa;
                int db = sb + ((dst[offset] * invA + 127) / 255);
                int dg = sg + ((dst[offset + 1] * invA + 127) / 255);
                int dr = sr + ((dst[offset + 2] * invA + 127) / 255);
                int da = sa + ((dst[offset + 3] * invA + 127) / 255);
                dst[offset] = (byte)(db > 255 ? 255 : db);
                dst[offset + 1] = (byte)(dg > 255 ? 255 : dg);
                dst[offset + 2] = (byte)(dr > 255 ? 255 : dr);
                dst[offset + 3] = (byte)(da > 255 ? 255 : da);
            }

            public byte[] DownsampleToBgraPremul()
            {
                var outBuf = new byte[OutW * OutH * 4];
                int srcStride = W * 4;
                for (int y = 0; y < OutH; y++)
                {
                    int sy0 = y * 2 * srcStride;
                    int sy1 = sy0 + srcStride;
                    int dstRow = y * OutW * 4;
                    for (int x = 0; x < OutW; x++)
                    {
                        int sx0 = sy0 + x * 8;
                        int sx1 = sy1 + x * 8;
                        int b = (MainBuf[sx0] + MainBuf[sx0 + 4] + MainBuf[sx1] + MainBuf[sx1 + 4] + 2) >> 2;
                        int g = (MainBuf[sx0 + 1] + MainBuf[sx0 + 5] + MainBuf[sx1 + 1] + MainBuf[sx1 + 5] + 2) >> 2;
                        int r = (MainBuf[sx0 + 2] + MainBuf[sx0 + 6] + MainBuf[sx1 + 2] + MainBuf[sx1 + 6] + 2) >> 2;
                        int a = (MainBuf[sx0 + 3] + MainBuf[sx0 + 7] + MainBuf[sx1 + 3] + MainBuf[sx1 + 7] + 2) >> 2;
                        int d = dstRow + x * 4;
                        outBuf[d] = (byte)b;
                        outBuf[d + 1] = (byte)g;
                        outBuf[d + 2] = (byte)r;
                        outBuf[d + 3] = (byte)a;
                    }
                }
                return outBuf;
            }
        }

        #endregion

        #region Math, Transform & Property Interpolation

        private struct Pt
        {
            public float X;
            public float Y;
            public Pt(float x, float y) { X = x; Y = y; }
            public static Pt operator +(Pt a, Pt b) => new Pt(a.X + b.X, a.Y + b.Y);
            public static Pt operator -(Pt a, Pt b) => new Pt(a.X - b.X, a.Y - b.Y);
            public static Pt operator -(Pt a) => new Pt(-a.X, -a.Y);
            public static Pt Mid(Pt a, Pt b) => new Pt((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);
            public static Pt Lerp(Pt a, Pt b, float t) => new Pt(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            public static float DistSq(Pt a, Pt b) { float dx = a.X - b.X, dy = a.Y - b.Y; return dx * dx + dy * dy; }
            public static float Dist(Pt a, Pt b) => (float)Math.Sqrt(DistSq(a, b));
            public static Pt Norm(Pt v)
            {
                float d = (float)Math.Sqrt(v.X * v.X + v.Y * v.Y);
                return d > 1e-6f ? new Pt(v.X / d, v.Y / d) : new Pt(1f, 0f);
            }
        }

        private struct Mat2D
        {
            public float M11, M12, M21, M22, Dx, Dy;

            public static readonly Mat2D Identity = new Mat2D { M11 = 1f, M22 = 1f };

            public static Mat2D Translate(float x, float y) => new Mat2D { M11 = 1f, M22 = 1f, Dx = x, Dy = y };
            public static Mat2D Scale(float sx, float sy) => new Mat2D { M11 = sx, M22 = sy };
            public static Mat2D Rotate(float rad)
            {
                float c = (float)Math.Cos(rad);
                float s = (float)Math.Sin(rad);
                return new Mat2D { M11 = c, M12 = s, M21 = -s, M22 = c };
            }
            public static Mat2D SkewX(float rad)
            {
                return new Mat2D { M11 = 1f, M21 = (float)Math.Tan(rad), M22 = 1f };
            }

            public static Mat2D operator *(Mat2D a, Mat2D b)
            {
                // Applies b first, then a: v' = a * (b * v)
                return new Mat2D
                {
                    M11 = a.M11 * b.M11 + a.M21 * b.M12,
                    M12 = a.M12 * b.M11 + a.M22 * b.M12,
                    M21 = a.M11 * b.M21 + a.M21 * b.M22,
                    M22 = a.M12 * b.M21 + a.M22 * b.M22,
                    Dx = a.M11 * b.Dx + a.M21 * b.Dy + a.Dx,
                    Dy = a.M12 * b.Dx + a.M22 * b.Dy + a.Dy
                };
            }

            public Pt Transform(float x, float y) => new Pt(M11 * x + M21 * y + Dx, M12 * x + M22 * y + Dy);

            public float ApproxScale()
            {
                float sx = (float)Math.Sqrt(M11 * M11 + M12 * M12);
                float sy = (float)Math.Sqrt(M21 * M21 + M22 * M22);
                return (sx + sy) * 0.5f;
            }
        }

        private static Mat2D BuildTransformMatrix(LottieTransform ks, float frame)
        {
            if (ks == null) return Mat2D.Identity;
            Pt pos = ReadVec2(ks.Position, frame, 0f, 0f);
            Pt anc = ReadVec2(ks.Anchor, frame, 0f, 0f);
            Pt scl = ReadVec2(ks.Scale, frame, 100f, 100f);
            float rot = ReadScalar(ks.Rotation, frame, 0f);
            float sk = ReadScalar(ks.Skew, frame, 0f);
            float sa = ReadScalar(ks.SkewAxis, frame, 0f);

            Mat2D m = Mat2D.Translate(pos.X, pos.Y);
            if (Math.Abs(rot) > 1e-4f) m = m * Mat2D.Rotate(rot * DegToRad);
            if (Math.Abs(sk) > 1e-4f)
            {
                if (Math.Abs(sa) > 1e-4f) m = m * Mat2D.Rotate(-sa * DegToRad);
                m = m * Mat2D.SkewX(-sk * DegToRad);
                if (Math.Abs(sa) > 1e-4f) m = m * Mat2D.Rotate(sa * DegToRad);
            }
            if (Math.Abs(scl.X - 100f) > 1e-3f || Math.Abs(scl.Y - 100f) > 1e-3f)
                m = m * Mat2D.Scale(scl.X / 100f, scl.Y / 100f);
            if (Math.Abs(anc.X) > 1e-4f || Math.Abs(anc.Y) > 1e-4f)
                m = m * Mat2D.Translate(-anc.X, -anc.Y);
            return m;
        }

        private static float ReadScalar(object propObj, float frame, float defaultVal)
        {
            var arr = ReadNumberArray(propObj, frame);
            if (arr != null && arr.Count > 0) return arr[0];
            return defaultVal;
        }

        private static Pt ReadVec2(object propObj, float frame, float defX, float defY)
        {
            var d = propObj as Dictionary<string, object>;
            if (d != null && GetBool(d, "s", false))
            {
                float x = ReadScalar(GetRaw(d, "x"), frame, defX);
                float y = ReadScalar(GetRaw(d, "y"), frame, defY);
                return new Pt(x, y);
            }
            var arr = ReadNumberArray(propObj, frame);
            if (arr == null || arr.Count == 0) return new Pt(defX, defY);
            if (arr.Count == 1) return new Pt(arr[0], defY);
            return new Pt(arr[0], arr[1]);
        }

        private static uint ReadColor(object propObj, float frame, float alphaMul)
        {
            var arr = ReadNumberArray(propObj, frame);
            if (arr == null || arr.Count < 3) return PackColor(0, 0, 0, alphaMul);
            float norm = (arr[0] > 1.01f || arr[1] > 1.01f || arr[2] > 1.01f) ? (1f / 255f) : 1f;
            float r = Clamp01(arr[0] * norm);
            float g = Clamp01(arr[1] * norm);
            float b = Clamp01(arr[2] * norm);
            float a = arr.Count >= 4 ? Clamp01(arr[3] * norm) : 1f;
            return PackColor(r, g, b, Clamp01(a * alphaMul));
        }

        private static uint PackColor(float r, float g, float b, float a)
        {
            uint ir = (uint)Math.Round(Clamp01(r) * 255f);
            uint ig = (uint)Math.Round(Clamp01(g) * 255f);
            uint ib = (uint)Math.Round(Clamp01(b) * 255f);
            uint ia = (uint)Math.Round(Clamp01(a) * 255f);
            return ir | (ig << 8) | (ib << 16) | (ia << 24);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        private static List<float> ReadNumberArray(object propObj, float frame)
        {
            if (propObj == null) return null;
            if (propObj is double num) return new List<float>(1) { (float)num };
            if (propObj is List<object> rawList) return ExtractFloatList(rawList);

            var d = propObj as Dictionary<string, object>;
            if (d == null) return null;
            object kObj;
            if (!d.TryGetValue("k", out kObj) || kObj == null) return null;

            if (kObj is double kd) return new List<float>(1) { (float)kd };
            var kArr = kObj as List<object>;
            if (kArr == null || kArr.Count == 0) return null;

            // Static array of numbers
            if (!(kArr[0] is Dictionary<string, object>))
                return ExtractFloatList(kArr);

            // Animated keyframes
            int kfCount = kArr.Count;
            var kf0 = (Dictionary<string, object>)kArr[0];
            float t0 = (float)GetDouble(kf0, "t", 0.0);
            if (frame <= t0 || kfCount == 1)
                return ExtractKeyframeValues(kf0, "s");

            for (int i = 0; i < kfCount - 1; i++)
            {
                var cur = kArr[i] as Dictionary<string, object>;
                var nxt = kArr[i + 1] as Dictionary<string, object>;
                if (cur == null || nxt == null) continue;
                float ct = (float)GetDouble(cur, "t", 0.0);
                float nt = (float)GetDouble(nxt, "t", ct);
                if (frame < nt)
                {
                    var sVals = ExtractKeyframeValues(cur, "s");
                    if (sVals == null) return null;
                    if (GetDouble(cur, "h", 0.0) > 0.5 || nt <= ct) return sVals;

                    var eVals = ExtractKeyframeValues(cur, "e") ?? ExtractKeyframeValues(nxt, "s");
                    if (eVals == null || eVals.Count != sVals.Count) return sVals;

                    float linT = Clamp01((frame - ct) / (nt - ct));
                    var outObj = GetObj(cur, "o");
                    var inObj = GetObj(cur, "i");
                    var toArr = ExtractFloatList(GetArr(cur, "to"));
                    var tiArr = ExtractFloatList(GetArr(cur, "ti"));

                    var res = new List<float>(sVals.Count);
                    if (toArr != null && tiArr != null && toArr.Count >= 2 && tiArr.Count >= 2 && sVals.Count >= 2)
                    {
                        float eased = SolveCubicBezierAxis(outObj, inObj, 0, linT);
                        float inv = 1f - eased;
                        float b0 = inv * inv * inv;
                        float b1 = 3f * inv * inv * eased;
                        float b2 = 3f * inv * eased * eased;
                        float b3 = eased * eased * eased;
                        for (int c = 0; c < sVals.Count; c++)
                        {
                            float p0 = sVals[c];
                            float p3 = eVals[c];
                            if (c < toArr.Count && c < tiArr.Count)
                            {
                                float c1 = p0 + toArr[c];
                                float c2 = p3 + tiArr[c];
                                res.Add(b0 * p0 + b1 * c1 + b2 * c2 + b3 * p3);
                            }
                            else
                            {
                                res.Add(p0 + (p3 - p0) * eased);
                            }
                        }
                        return res;
                    }

                    for (int c = 0; c < sVals.Count; c++)
                    {
                        float eased = SolveCubicBezierAxis(outObj, inObj, c, linT);
                        res.Add(sVals[c] + (eVals[c] - sVals[c]) * eased);
                    }
                    return res;
                }
            }

            // At or after last keyframe
            var lastKf = kArr[kfCount - 1] as Dictionary<string, object>;
            var lastS = ExtractKeyframeValues(lastKf, "s");
            if (lastS != null) return lastS;
            if (kfCount >= 2)
            {
                var prevKf = kArr[kfCount - 2] as Dictionary<string, object>;
                return ExtractKeyframeValues(prevKf, "e") ?? ExtractKeyframeValues(prevKf, "s");
            }
            return null;
        }

        private static float SolveCubicBezierAxis(Dictionary<string, object> o, Dictionary<string, object> i, int axis, float t)
        {
            if (o == null || i == null) return t;
            float ox = ReadAxisFloat(o, "x", axis, 0f);
            float oy = ReadAxisFloat(o, "y", axis, 0f);
            float ix = ReadAxisFloat(i, "x", axis, 1f);
            float iy = ReadAxisFloat(i, "y", axis, 1f);
            if (Math.Abs(ox - oy) < 1e-4f && Math.Abs(ix - iy) < 1e-4f) return t;

            // Solve Bx(u) = t
            float lo = 0f, hi = 1f, u = t;
            for (int iter = 0; iter < 5; iter++)
            {
                float inv = 1f - u;
                float bx = 3f * inv * inv * u * ox + 3f * inv * u * u * ix + u * u * u;
                if (Math.Abs(bx - t) < 1e-4f) break;
                float dbx = 3f * inv * inv * ox + 6f * inv * u * (ix - ox) + 3f * u * u * (1f - ix);
                if (bx < t) lo = u; else hi = u;
                if (Math.Abs(dbx) > 1e-4f)
                {
                    float next = u - (bx - t) / dbx;
                    u = (next >= lo && next <= hi) ? next : 0.5f * (lo + hi);
                }
                else u = 0.5f * (lo + hi);
            }
            float iu = 1f - u;
            return 3f * iu * iu * u * oy + 3f * iu * u * u * iy + u * u * u;
        }

        private static float ReadAxisFloat(Dictionary<string, object> obj, string key, int axis, float defVal)
        {
            object v;
            if (!obj.TryGetValue(key, out v) || v == null) return defVal;
            if (v is double d) return (float)d;
            var arr = v as List<object>;
            if (arr != null && arr.Count > 0)
            {
                int pick = Math.Min(axis, arr.Count - 1);
                if (arr[pick] is double ad) return (float)ad;
            }
            return defVal;
        }

        private static List<float> ExtractKeyframeValues(Dictionary<string, object> kf, string key)
        {
            if (kf == null) return null;
            object v;
            if (!kf.TryGetValue(key, out v) || v == null) return null;
            if (v is double d) return new List<float>(1) { (float)d };
            if (v is List<object> list) return ExtractFloatList(list);
            return null;
        }

        private static List<float> ExtractFloatList(List<object> list)
        {
            if (list == null) return null;
            var res = new List<float>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is double d) res.Add((float)d);
            }
            return res;
        }

        private static BezierPath ReadShapeBezier(object propObj, float frame)
        {
            var d = propObj as Dictionary<string, object>;
            if (d == null) return null;
            object kObj;
            if (!d.TryGetValue("k", out kObj) || kObj == null) return null;

            if (kObj is Dictionary<string, object> staticShape)
                return ParseBezierDict(staticShape);

            var kArr = kObj as List<object>;
            if (kArr == null || kArr.Count == 0) return null;

            if (kArr[0] is Dictionary<string, object> first)
            {
                // Either [ {c,v,i,o} ] static wrapper OR keyframes [ {t, s, e} ]
                if (!first.ContainsKey("t") && first.ContainsKey("v"))
                    return ParseBezierDict(first);
            }

            int count = kArr.Count;
            var kf0 = kArr[0] as Dictionary<string, object>;
            if (kf0 == null) return null;
            float t0 = (float)GetDouble(kf0, "t", 0.0);
            if (frame <= t0 || count == 1)
                return UnpackShapeFromKeyframe(kf0, "s");

            for (int i = 0; i < count - 1; i++)
            {
                var cur = kArr[i] as Dictionary<string, object>;
                var nxt = kArr[i + 1] as Dictionary<string, object>;
                if (cur == null || nxt == null) continue;
                float ct = (float)GetDouble(cur, "t", 0.0);
                float nt = (float)GetDouble(nxt, "t", ct);
                if (frame < nt)
                {
                    var sShape = UnpackShapeFromKeyframe(cur, "s");
                    if (sShape == null) return null;
                    if (GetDouble(cur, "h", 0.0) > 0.5 || nt <= ct) return sShape;

                    var eShape = UnpackShapeFromKeyframe(cur, "e") ?? UnpackShapeFromKeyframe(nxt, "s");
                    if (eShape == null || eShape.Vertices.Count != sShape.Vertices.Count) return sShape;

                    float linT = Clamp01((frame - ct) / (nt - ct));
                    float eased = SolveCubicBezierAxis(GetObj(cur, "o"), GetObj(cur, "i"), 0, linT);
                    return LerpBezier(sShape, eShape, eased);
                }
            }

            var lastKf = kArr[count - 1] as Dictionary<string, object>;
            var lastShape = UnpackShapeFromKeyframe(lastKf, "s");
            if (lastShape != null) return lastShape;
            if (count >= 2)
            {
                var prevKf = kArr[count - 2] as Dictionary<string, object>;
                return UnpackShapeFromKeyframe(prevKf, "e") ?? UnpackShapeFromKeyframe(prevKf, "s");
            }
            return null;
        }

        private static BezierPath UnpackShapeFromKeyframe(Dictionary<string, object> kf, string key)
        {
            if (kf == null) return null;
            object v;
            if (!kf.TryGetValue(key, out v) || v == null) return null;
            if (v is Dictionary<string, object> sd) return ParseBezierDict(sd);
            if (v is List<object> arr && arr.Count > 0 && arr[0] is Dictionary<string, object> sd0)
                return ParseBezierDict(sd0);
            return null;
        }

        private static BezierPath ParseBezierDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var vArr = GetArr(d, "v");
            if (vArr == null || vArr.Count == 0) return null;
            var iArr = GetArr(d, "i");
            var oArr = GetArr(d, "o");
            var path = new BezierPath { Closed = GetBool(d, "c", false) };
            for (int k = 0; k < vArr.Count; k++)
            {
                path.Vertices.Add(ReadPtPair(vArr[k]));
                path.InTangents.Add(iArr != null && k < iArr.Count ? ReadPtPair(iArr[k]) : new Pt(0, 0));
                path.OutTangents.Add(oArr != null && k < oArr.Count ? ReadPtPair(oArr[k]) : new Pt(0, 0));
            }
            return path;
        }

        private static Pt ReadPtPair(object o)
        {
            var arr = o as List<object>;
            if (arr == null || arr.Count < 2) return new Pt(0, 0);
            float x = arr[0] is double xd ? (float)xd : 0f;
            float y = arr[1] is double yd ? (float)yd : 0f;
            return new Pt(x, y);
        }

        private static BezierPath LerpBezier(BezierPath a, BezierPath b, float t)
        {
            var res = new BezierPath { Closed = a.Closed };
            int n = Math.Min(a.Vertices.Count, b.Vertices.Count);
            for (int k = 0; k < n; k++)
            {
                res.Vertices.Add(Pt.Lerp(a.Vertices[k], b.Vertices[k], t));
                res.InTangents.Add(Pt.Lerp(a.InTangents[k], b.InTangents[k], t));
                res.OutTangents.Add(Pt.Lerp(a.OutTangents[k], b.OutTangents[k], t));
            }
            return res;
        }

        #endregion

        #region Minimal JSON Parser & Helpers

        private static object GetRaw(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v)) ? v : null;
        }

        private static Dictionary<string, object> GetObj(Dictionary<string, object> d, string key) => GetRaw(d, key) as Dictionary<string, object>;
        private static List<object> GetArr(Dictionary<string, object> d, string key) => GetRaw(d, key) as List<object>;
        private static string GetString(Dictionary<string, object> d, string key) => GetRaw(d, key) as string;

        private static double GetDouble(Dictionary<string, object> d, string key, double defVal)
        {
            object v = GetRaw(d, key);
            if (v is double dd) return dd;
            if (v is bool bb) return bb ? 1.0 : 0.0;
            return defVal;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool defVal)
        {
            object v = GetRaw(d, key);
            if (v is bool bb) return bb;
            if (v is double dd) return Math.Abs(dd) > 0.5;
            return defVal;
        }

        private static uint ParseHexColor(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return 0xFF000000u;
            string s = hex[0] == '#' ? hex.Substring(1) : hex;
            if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                byte r = (byte)((rgb >> 16) & 0xFF);
                byte g = (byte)((rgb >> 8) & 0xFF);
                byte b = (byte)(rgb & 0xFF);
                return r | ((uint)g << 8) | ((uint)b << 16) | 0xFF000000u;
            }
            return 0xFF000000u;
        }

        private sealed class JsonParser
        {
            private readonly string _s;
            private int _pos;

            public JsonParser(string s) { _s = s ?? string.Empty; }

            public object ParseValue(int depth = 0)
            {
                if (depth > 56) throw new InvalidOperationException("JSON too deep");
                SkipWs();
                if (_pos >= _s.Length) return null;
                char ch = _s[_pos];
                if (ch == '{') return ParseObject(depth + 1);
                if (ch == '[') return ParseArray(depth + 1);
                if (ch == '"') return ParseString();
                if (ch == 't') { _pos += 4; return true; }
                if (ch == 'f') { _pos += 5; return false; }
                if (ch == 'n') { _pos += 4; return null; }
                return ParseNumber();
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                _pos++; // '{'
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == '}') { _pos++; return dict; }

                while (_pos < _s.Length)
                {
                    SkipWs();
                    string key = ParseString();
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ':') _pos++;
                    object val = ParseValue(depth);
                    dict[key] = val;
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') { _pos++; continue; }
                    if (_pos < _s.Length && _s[_pos] == '}') { _pos++; break; }
                    break;
                }
                return dict;
            }

            private List<object> ParseArray(int depth)
            {
                _pos++; // '['
                var list = new List<object>();
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == ']') { _pos++; return list; }

                while (_pos < _s.Length)
                {
                    list.Add(ParseValue(depth));
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') { _pos++; continue; }
                    if (_pos < _s.Length && _s[_pos] == ']') { _pos++; break; }
                    break;
                }
                return list;
            }

            private string ParseString()
            {
                if (_pos >= _s.Length || _s[_pos] != '"') return string.Empty;
                _pos++;
                int start = _pos;
                StringBuilder sb = null;
                while (_pos < _s.Length)
                {
                    char c = _s[_pos++];
                    if (c == '"')
                    {
                        return sb == null ? _s.Substring(start, _pos - start - 1) : sb.ToString();
                    }
                    if (c == '\\')
                    {
                        if (sb == null) sb = new StringBuilder(_s, start, _pos - start - 1, 64);
                        if (_pos >= _s.Length) break;
                        char esc = _s[_pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 <= _s.Length && int.TryParse(_s.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                                {
                                    sb.Append((char)cp);
                                    _pos += 4;
                                }
                                break;
                            default: sb.Append(esc); break;
                        }
                    }
                    else if (sb != null)
                    {
                        sb.Append(c);
                    }
                }
                return sb != null ? sb.ToString() : _s.Substring(start);
            }

            private double ParseNumber()
            {
                int start = _pos;
                while (_pos < _s.Length)
                {
                    char c = _s[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        _pos++;
                    else
                        break;
                }
                string sub = _s.Substring(start, _pos - start);
                return double.TryParse(sub, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0.0;
            }

            private void SkipWs()
            {
                while (_pos < _s.Length)
                {
                    char c = _s[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                    else break;
                }
            }
        }

        #endregion
    }
}
