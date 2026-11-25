using VNdev.Core.Io;
using VNdev.Core.Model;

namespace VNdev.Core.Tests;

public class PlayerProgressTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 25, 20, 0, 0, TimeSpan.FromHours(7));

    private static LoadedProject Project()
    {
        var loaded = ProjectIo.CreateNew("Thử kết thúc", null, new List<string> { "vi" });
        var graph = loaded.Graphs["chapter_1"];
        graph.Nodes.Clear();
        graph.Nodes.Add(new EndingNode { Id = "e1", Name = new Localized("vi", "Vui"), Cg = "assets/backgrounds/a.png" });
        graph.Nodes.Add(new EndingNode { Id = "e2", Name = new Localized("vi", "Buồn"), Cg = "assets/backgrounds/a.png" });
        graph.Nodes.Add(new EndingNode { Id = "e3", Name = new Localized("vi", "Mở") });
        return loaded;
    }

    [Test]
    public void Chi_lan_dau_dat_ket_thuc_moi_tinh_la_mo_khoa_moi()
    {
        var p = new PlayerProgress();
        Check.Equal(true, p.Unlock("chapter_1", "e1", At));
        Check.Equal(false, p.Unlock("chapter_1", "e1", At.AddDays(1)));
        Check.Equal(At, p.Endings["chapter_1/e1"]);
    }

    [Test]
    public void Cung_id_node_o_hai_chuong_la_hai_ket_thuc_khac_nhau()
    {
        var p = new PlayerProgress();
        p.Unlock("chapter_1", "e1", At);
        Check.Equal(false, p.Has("chapter_2", "e1"));
    }

    [Test]
    public void Danh_sach_theo_du_an_bo_ket_thuc_da_xoa_va_hien_cai_chua_dat()
    {
        var p = new PlayerProgress();
        p.Unlock("chapter_1", "e2", At);
        p.Unlock("chapter_1", "da_xoa", At);
        var list = p.ListEndings(Project());
        Check.SequenceEqual(new[] { "e1", "e2", "e3" }, list.Select(e => e.Ending.Id));
        Check.SequenceEqual(new[] { false, true, false }, list.Select(e => e.Unlocked));
    }

    [Test]
    public void Anh_dung_chung_chi_hien_mot_lan_va_mo_khi_dat_mot_ket_thuc()
    {
        var p = new PlayerProgress();
        var cgs = p.ListCgs(Project());
        Check.Equal(1, cgs.Count);
        Check.Equal(false, cgs[0].Unlocked);

        p.Unlock("chapter_1", "e2", At);
        Check.Equal(true, p.ListCgs(Project())[0].Unlocked);
    }

    [Test]
    public void Ghi_roi_doc_lai_tien_do_giu_nguyen()
    {
        var store = new ProgressStore(new MemoryFileSystem());
        var p = new PlayerProgress();
        p.Unlock("chapter_1", "e1", At);
        store.Write(p);
        Check.Equal(At, store.Read().Endings["chapter_1/e1"]);
    }

    [Test]
    public void File_tien_do_hong_thi_bat_dau_lai_nhung_giu_ban_cu()
    {
        var fs = new MemoryFileSystem();
        fs.WriteText(ProgressStore.FileName, "{ bị cắt dở");
        Check.Equal(0, new ProgressStore(fs).Read().Endings.Count);
        Check.Equal("{ bị cắt dở", fs.ReadText(ProgressStore.BackupName));
    }
}
