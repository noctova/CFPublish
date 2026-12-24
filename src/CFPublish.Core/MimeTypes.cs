namespace CFPublish.Core;

public static class MimeTypes
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = "text/html", ["htm"] = "text/html", ["css"] = "text/css",
        ["js"] = "text/javascript", ["mjs"] = "text/javascript", ["json"] = "application/json",
        ["map"] = "application/json", ["webmanifest"] = "application/manifest+json", ["xml"] = "text/xml",
        ["txt"] = "text/plain", ["md"] = "text/markdown", ["csv"] = "text/csv", ["ics"] = "text/calendar",
        ["png"] = "image/png", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif",
        ["webp"] = "image/webp", ["avif"] = "image/avif", ["svg"] = "image/svg+xml",
        ["ico"] = "image/vnd.microsoft.icon", ["bmp"] = "image/bmp", ["tif"] = "image/tiff", ["tiff"] = "image/tiff",
        ["woff"] = "font/woff", ["woff2"] = "font/woff2", ["ttf"] = "font/ttf", ["otf"] = "font/otf",
        ["mp3"] = "audio/mpeg", ["wav"] = "audio/wav", ["ogg"] = "audio/ogg", ["oga"] = "audio/ogg",
        ["m4a"] = "audio/mp4", ["flac"] = "audio/flac", ["opus"] = "audio/ogg",
        ["mp4"] = "video/mp4", ["webm"] = "video/webm", ["mov"] = "video/quicktime", ["m4v"] = "video/x-m4v",
        ["pdf"] = "application/pdf", ["zip"] = "application/zip", ["gz"] = "application/gzip",
        ["7z"] = "application/x-7z-compressed", ["rar"] = "application/vnd.rar", ["wasm"] = "application/wasm",
        ["apk"] = "application/vnd.android.package-archive", ["msi"] = "application/x-msi",
        ["rtf"] = "application/rtf", ["glb"] = "model/gltf-binary", ["gltf"] = "model/gltf+json",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    public static string For(string fileName) =>
        Map.GetValueOrDefault(Path.GetExtension(fileName).TrimStart('.'), "application/octet-stream");
}
