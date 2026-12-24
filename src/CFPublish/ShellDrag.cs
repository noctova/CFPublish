using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Threading;
using CFPublish.Core;
using IComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using static CFPublish.Core.Lang;

namespace CFPublish;

/// <summary>
/// R2 dosyalarını Windows Gezgini'ne "sanal dosya" olarak sürükler. Gezgin içeriği bırakıldıktan sonra ister;
/// ilerleme, iptal ve üzerine yazma sorusu Gezgin'in kendi penceresindedir.
/// </summary>
internal sealed class ShellDrag : IComDataObject, IDataObjectAsyncCapability
{
    private const int Hglobal = 1, Istream = 4;
    private static readonly short Descriptor = Format("FileGroupDescriptorW"), Contents = Format("FileContents"), Preferred = Format("Preferred DropEffect");

    private readonly R2Client _client;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<R2Stream> _streams = [];
    private readonly Action<string, bool> _say;
    private readonly Task<IReadOnlyList<DownloadItem>> _plan;
    private bool _async = true, _running, _failed;

    /// <summary>Gezgin'in o anda sürdürdüğü kopyalama sayısı; program kapatılırken sorulur.</summary>
    public static int Running { get; private set; }

    /// <param name="plan">Klasörlerin içi sürükleme sürerken listelenir, bırakınca beklenmez.</param>
    public ShellDrag(R2Client client, Func<CancellationToken, Task<IReadOnlyList<DownloadItem>>> plan, Action<string, bool> say)
    {
        (_client, _say) = (client, say);
        _plan = Task.Run(() => plan(_stop.Token));
    }

    /// <summary>Fare bırakılana kadar sürer.</summary>
    public void Run()
    {
        DoDragDrop(this, new Source(), 1 | 2, out _);
        // Uygulama içine ya da boşluğa bırakıldıysa dosya akışı istenmemiştir.
        if (!_running) Close();
    }

    private void Close()
    {
        _stop.Cancel();
        foreach (var s in _streams) s.Close();
        _streams.Clear();
    }

    /// <summary>COM çağrısı arayüz iş parçacığına gelir; ağı beklerken pencere donmasın diye iletiler işlenmeyi sürdürür.</summary>
    private TResult Wait<TResult>(Task<TResult> task)
    {
        if (!task.IsCompleted && _dispatcher.CheckAccess())
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            if (!task.IsCompleted) throw new COMException("iptal", unchecked((int)0x80004005));
        }
        try { return task.GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException && !_failed) { _failed = true; _say(T("Gezgin'e kopyalama tamamlanamadı. ", "Copying to File Explorer couldn't be completed. ") + ErrorText.For(ex), true); }
            // STG_E_READFAULT: Gezgin okuma hatasını kendi penceresinde gösterir.
            throw new COMException(ex.Message, unchecked((int)0x8003001E));
        }
    }

    public int QueryGetData(ref FORMATETC f) =>
        (f.cfFormat == Descriptor || f.cfFormat == Preferred) && ((int)f.tymed & Hglobal) != 0 || f.cfFormat == Contents && ((int)f.tymed & Istream) != 0 ? 0 : unchecked((int)0x80040064);

    public void GetData(ref FORMATETC f, out STGMEDIUM medium)
    {
        medium = default;
        if (QueryGetData(ref f) is var hr and not 0) Marshal.ThrowExceptionForHR(hr);
        if (f.cfFormat == Preferred) { medium = Global(BitConverter.GetBytes(1)); return; }
        var items = Wait(_plan);
        if (f.cfFormat == Descriptor) { medium = Global(Describe(items)); return; }
        if (f.lindex < 0 || f.lindex >= items.Count || items[f.lindex].IsFolder) Marshal.ThrowExceptionForHR(unchecked((int)0x80040068));
        var stream = new R2Stream(this, items[f.lindex]);
        _streams.Add(stream);
        medium.tymed = TYMED.TYMED_ISTREAM;
        medium.unionmember = Marshal.GetComInterfaceForObject<R2Stream, IStream>(stream);
    }

    private static byte[] Describe(IReadOnlyList<DownloadItem> items)
    {
        // FILEGROUPDESCRIPTORW: sayı, ardından her biri 592 baytlık FILEDESCRIPTORW.
        const int Size = 592;
        var data = new byte[4 + items.Count * Size];
        BitConverter.TryWriteBytes(data, items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.RelativePath.Length > 259) throw new COMException("yol uzun", unchecked((int)0x800700CE));
            var d = data.AsSpan(4 + i * Size, Size);
            // FD_ATTRIBUTES | FD_FILESIZE | FD_WRITESTIME | FD_PROGRESSUI | FD_UNICODE
            BitConverter.TryWriteBytes(d, 0x4 | (item.IsFolder ? 0 : 0x40) | (item.Modified is null ? 0 : 0x20) | 0x4000 | unchecked((int)0x80000000));
            BitConverter.TryWriteBytes(d[36..], item.IsFolder ? 0x10 : 0x80);
            if (item.Modified is { } date) BitConverter.TryWriteBytes(d[56..], date.ToFileTime());
            BitConverter.TryWriteBytes(d[64..], (int)(item.Size >> 32));
            BitConverter.TryWriteBytes(d[68..], unchecked((uint)item.Size));
            Encoding.Unicode.GetBytes(item.RelativePath, d[72..]);
        }
        return data;
    }

    private static STGMEDIUM Global(byte[] data)
    {
        var memory = GlobalAlloc(0x42, (nuint)data.Length);
        if (memory == 0) throw new OutOfMemoryException();
        Marshal.Copy(data, 0, GlobalLock(memory), data.Length);
        GlobalUnlock(memory);
        return new() { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
        FORMATETC Make(short format, int tymed) => new() { cfFormat = format, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = (TYMED)tymed };
        FORMATETC[] all = [Make(Descriptor, Hglobal), Make(Contents, Istream), Make(Preferred, Hglobal)];
        Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)all.Length, all, out var result));
        return result;
    }

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotImplementedException();
    public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut) { formatOut = default; return unchecked((int)0x80004001); }
    public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) => throw new NotImplementedException();
    public int DAdvise(ref FORMATETC format, ADVF advf, IAdviseSink adviseSink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
    public void DUnadvise(int connection) => throw new NotImplementedException();
    public int EnumDAdvise(out IEnumSTATDATA? enumAdvise) { enumAdvise = null; return unchecked((int)0x80040003); }

    public int SetAsyncMode(bool on) { _async = on; return 0; }
    public int GetAsyncMode(out bool on) { on = _async; return 0; }
    public int InOperation(out bool running) { running = _running; return 0; }
    public int StartOperation(nint reserved)
    {
        _running = true;
        Running++;
        _dispatcher.BeginInvoke(() => _say(T("Dosyalar Windows Gezgini'ne kopyalanıyor. İlerlemeyi ve iptali Gezgin'in penceresinde bulursun.", "Files are being copied to File Explorer. Progress and cancel are in File Explorer's own window."), false));
        return 0;
    }
    public int EndOperation(int result, nint reserved, uint effects)
    {
        if (!_running) return 0;
        _running = false;
        Running--;
        _dispatcher.BeginInvoke(() =>
        {
            Close();
            if (!_failed) _say(result >= 0 && effects != 0 ? T("Windows Gezgini'ne kopyalandı.", "Copied to File Explorer.") : T("Windows Gezgini'ne kopyalama durduruldu.", "Copying to File Explorer was stopped."), false);
        });
        return 0;
    }

    /// <summary>Gezgin'in okuduğu tek bir R2 dosyası.</summary>
    private sealed class R2Stream(ShellDrag owner, DownloadItem item) : IStream
    {
        private readonly R2Reader _reader = new(owner._client, item.Key);

        public void Close() => _reader.Dispose();

        private int Fill(byte[] buffer, int count) => owner.Wait(Task.Run(async () =>
        {
            var done = 0;
            for (int n; done < count && (n = await _reader.ReadAsync(buffer.AsMemory(done, count - done), owner._stop.Token)) > 0;) done += n;
            return done;
        }));

        public void Read(byte[] buffer, int count, nint read)
        {
            var n = Fill(buffer, count);
            if (read != 0) Marshal.WriteInt32(read, n);
        }

        public void CopyTo(IStream target, long count, nint read, nint written)
        {
            var buffer = new byte[1 << 17];
            long total = 0;
            for (int n; total < count && (n = Fill(buffer, (int)Math.Min(buffer.Length, count - total))) > 0; total += n) target.Write(buffer, n, 0);
            if (read != 0) Marshal.WriteInt64(read, total);
            if (written != 0) Marshal.WriteInt64(written, total);
        }

        public void Seek(long move, int origin, nint position)
        {
            var to = origin switch { 0 => move, 1 => _reader.Position + move, _ => item.Size + move };
            if (to < 0) Marshal.ThrowExceptionForHR(unchecked((int)0x80030001));
            _reader.Seek(to);
            if (position != 0) Marshal.WriteInt64(position, to);
        }

        public void Stat(out STATSTG stat, int flags) => stat = new() { type = 2, cbSize = item.Size, pwcsName = (flags & 1) != 0 ? null! : Path.GetFileName(item.RelativePath) };

        private static void Unsupported() => Marshal.ThrowExceptionForHR(unchecked((int)0x80030001));
        public void Write(byte[] buffer, int count, nint written) => Unsupported();
        public void SetSize(long size) => Unsupported();
        public void Commit(int flags) { }
        public void Revert() { }
        public void LockRegion(long offset, long count, int type) => Unsupported();
        public void UnlockRegion(long offset, long count, int type) => Unsupported();
        public void Clone(out IStream copy) { copy = null!; Unsupported(); }
    }

    private sealed class Source : IDropSource
    {
        // Esc iptal eder; sol düğme bırakılınca bırakma gerçekleşir.
        public int QueryContinueDrag(bool escape, uint keys) => escape ? 0x40101 : (keys & 1) == 0 ? 0x40100 : 0;
        public int GiveFeedback(uint effect) => 0x40102;
    }

    private static short Format(string name) => unchecked((short)RegisterClipboardFormat(name));
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("ole32.dll")] private static extern int DoDragDrop(IComDataObject data, IDropSource source, uint allowed, out uint effect);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(uint count, [MarshalAs(UnmanagedType.LPArray)] FORMATETC[] formats, out IEnumFORMATETC result);
}

[ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

[ComImport, Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataObjectAsyncCapability
{
    [PreserveSig] int SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool on);
    [PreserveSig] int GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool on);
    [PreserveSig] int StartOperation(nint reserved);
    [PreserveSig] int InOperation([MarshalAs(UnmanagedType.Bool)] out bool running);
    [PreserveSig] int EndOperation(int result, nint reserved, uint effects);
}
