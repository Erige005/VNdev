using VNdev.Core.Model;

namespace VNdev.Core.Io;

/// <summary>Đọc ghi tiến độ mở khoá, nằm cạnh các ô lưu (xem <see cref="SaveStore"/> vì sao không ở trong dự án).</summary>
public sealed class ProgressStore
{
    public const string FileName = "progress.json";
    public const string BackupName = "progress.bad.json";

    private readonly IFileSystem _fs;

    public ProgressStore(IFileSystem fs)
    {
        _fs = fs;
    }

    /// <summary>Đọc tiến độ. Chưa có hoặc không đọc được thì trả tiến độ trống.</summary>
    /// <remarks>
    /// File không đọc được thì chép ra một bản trước: lần mở khoá kế tiếp sẽ ghi
    /// đè, không giữ lại thì mất hẳn những gì người chơi đã đạt.
    /// </remarks>
    public PlayerProgress Read()
    {
        if (!_fs.Exists(FileName)) return new PlayerProgress();
        string? raw = null;
        try
        {
            raw = _fs.ReadText(FileName);
            var progress = ProjectIo.Deserialize<PlayerProgress>(raw, FileName);
            if (progress.Endings is not null && progress.FormatVersion <= PlayerProgress.CurrentFormatVersion) return progress;
        }
        catch (Exception ex) when (ex is ProjectLoadException or IOException)
        {
        }

        try
        {
            if (raw is not null) _fs.WriteText(BackupName, raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return new PlayerProgress();
    }

    public void Write(PlayerProgress progress) => _fs.WriteText(FileName, ProjectIo.Serialize(progress));
}
