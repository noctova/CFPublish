using System.Text;
using FakeCloudflare;

using var server = new FakeServer(8799) { DelayMs = 150 };
server.CustomDomains.Add(("dosyalar.ornek.test", true, "active"));
foreach (var (key, size) in new[] { ("kapak.png", 184_320), ("tanıtım videosu.mp4", 9_400_000), ("indir/uygulama-1.2.zip", 4_200_000), ("indir/uygulama-1.1.zip", 4_100_000), ("ses/açılış.mp3", 2_300_000), ("notlar.txt", 812) })
    server.Objects[key] = new byte[size];
server.Objects2["yedek/2026.zip"] = new byte[1_000_000];
Console.WriteLine($"{server.Url}  hesap={FakeServer.Account}");
await Task.Delay(Timeout.Infinite);
