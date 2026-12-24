using System.Runtime.InteropServices;
using System.Windows.Threading;
using CFPublish.Core;
using FakeCloudflare;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CFPublish.Tests;

[TestClass]
public class ShellDragTests
{
    /// <summary>Fareyi kullanmadan, geçici klasörün gerçek Windows Gezgini bırakma hedefine bırakır.</summary>
    [STATestMethod]
    public void Drop_OnRealExplorerFolder_WritesFilesAndFolders()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var dir = Directory.CreateTempSubdirectory("cfpublish-gezgin").FullName;
        using var server = new FakeServer();
        try
        {
            var big = new byte[5_000_000]; Random.Shared.NextBytes(big);
            server.Objects["k/film ş.mp4"] = big; server.Objects["k/alt/derin/not.txt"] = [1, 2, 3]; server.Objects["k/boş.txt"] = []; server.Objects["k/tek/"] = [];
            server.CutDownloads = 1;
            var r2 = new R2Client(new CloudflareApi(FakeServer.Token, FakeServer.Account, new Endpoints(server.Url + "/api", (_, _) => server.Url)), FakeServer.Token, FakeServer.Bucket, "default");
            List<string> said = [];
            var drag = new ShellDrag(r2, ct => DownloadPlanner.PlanAsync(r2, [], ["k/"], "", ct), (text, _) => said.Add(text));

            Marshal.ThrowExceptionForHR(SHParseDisplayName(dir, 0, out var pidl, 0, out _));
            Marshal.ThrowExceptionForHR(SHBindToObject(0, pidl, 0, typeof(IShellFolder).GUID, out var folder));
            Marshal.ThrowExceptionForHR(((IShellFolder)folder).CreateViewObject(0, typeof(IDropTarget).GUID, out var view));
            var target = (IDropTarget)view;
            uint effect = 1;
            Marshal.ThrowExceptionForHR(target.DragEnter(drag, 1, 0, ref effect));
            Assert.AreEqual(1u, effect);
            Marshal.ThrowExceptionForHR(target.Drop(drag, 0, 0, ref effect));

            var limit = DateTime.UtcNow.AddSeconds(30);
            var film = Path.Combine(dir, "k", "film ş.mp4");
            while (DateTime.UtcNow < limit && !said.Contains("Windows Gezgini'ne kopyalandı."))
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                Thread.Sleep(5);
            }
            var log = string.Join(" | ", said) + " " + string.Join(" | ", Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories));
            Assert.IsTrue(File.Exists(film), log);
            CollectionAssert.AreEqual(big, File.ReadAllBytes(film));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(dir, "k", "alt", "derin", "not.txt")));
            Assert.AreEqual(0, new FileInfo(Path.Combine(dir, "k", "boş.txt")).Length);
            Assert.IsTrue(Directory.Exists(Path.Combine(dir, "k", "tek")));
            Assert.AreEqual("Windows Gezgini'ne kopyalandı.", said[^1], log);
            Assert.AreEqual(0, ShellDrag.Running);
            Assert.AreEqual(4, server.Objects.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, nint context, out nint pidl, uint attributes, out uint found);
    [DllImport("shell32.dll")] private static extern int SHBindToObject(nint parent, nint pidl, nint context, [MarshalAs(UnmanagedType.LPStruct)] Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName(); void EnumObjects(); void BindToObject(); void BindToStorage(); void CompareIDs();
        [PreserveSig] int CreateViewObject(nint window, [MarshalAs(UnmanagedType.LPStruct)] Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keys, long point, ref uint effect);
        [PreserveSig] int DragOver(uint keys, long point, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(System.Runtime.InteropServices.ComTypes.IDataObject data, uint keys, long point, ref uint effect);
    }
}
