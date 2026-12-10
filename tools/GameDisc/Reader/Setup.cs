using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class Setup
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0].StartsWith("--extract", StringComparison.Ordinal))
            {
                bool fromImage = args.Length == 3 && args[0] == "--extract-image";
                bool fromDrive = args.Length == 3 && args[0] == "--extract-drive";
                if (!fromImage && !fromDrive && !(args.Length == 2 && args[0] == "--extract"))
                    return 2;
                using (var reader = new DiscReader(fromImage ? args[1] : null, fromDrive ? args[1] : null))
                    DiscExtractor.Extract(reader, args[args.Length - 1], p =>
                    {
                    }, CancellationToken.None);
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool elevated = args.Length == 3 && args[0] == "--elevated-drive";
            if (args.Length != 0 && !elevated && !(args.Length == 2 && (args[0] == "--drive" || args[0] == "--image")))
                return 2;
            using (var form = new SetupWindow(args.Length >= 2 ? args[1] : null, elevated ? args[2] : null, elevated))
                Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            if (args.Length == 0 || !args[0].StartsWith("--extract"))
                MessageBox.Show(ex.Message, "光盘文件恢复", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
                Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}

internal sealed class SetupWindow : Form
{
    readonly TextBox source = new TextBox();
    readonly TextBox target = new TextBox();
    readonly Button selectImage = new Button(), browse = new Button(), install = new Button(), cancelButton = new Button();
    readonly Label status = new Label();
    readonly ProgressBar bar = new ProgressBar();
    readonly bool elevated;
    CancellationTokenSource? operation;
    bool closeAfterCancel;
    internal SetupWindow(string? input, string? parent, bool isElevated)
    {
        elevated = isElevated;
        Text = "光盘文件恢复";
        Font = new Font("Microsoft YaHei UI", 10);
        ClientSize = new Size(575, 262);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        var sourceLabel = new Label
        {
            Text = "来源（光驱盘符或成品 ISO）",
            Left = 16,
            Top = 13,
            AutoSize = true
        };
        source.SetBounds(17, 40, 427, 28);
        source.Text = input ?? "";
        if (input == null)
        {
            string here = Path.GetPathRoot(Application.ExecutablePath);
            var drive = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom).OrderByDescending(d => String.Equals(d.Name, here, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (drive != null)
                source.Text = drive.Name;
        }

        selectImage.Text = "选择 ISO…";
        selectImage.SetBounds(453, 38, 105, 32);
        selectImage.Click += (s, e) =>
        {
            using (var d = new OpenFileDialog
            {
                Filter = "光盘镜像 (*.iso)|*.iso",
                Title = "选择成品 DVD 镜像"
            }

            )
                if (d.ShowDialog(this) == DialogResult.OK)
                    source.Text = d.FileName;
        };
        var label = new Label
        {
            Text = "恢复位置（在此创建子目录）",
            Left = 16,
            Top = 83,
            AutoSize = true
        };
        target.SetBounds(17, 111, 427, 28);
        target.Text = parent ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        browse.Text = "浏览…";
        browse.SetBounds(453, 109, 105, 32);
        browse.Click += (s, e) =>
        {
            using (var d = new FolderBrowserDialog
            {
                Description = "选择恢复目录的上级文件夹"
            }

            )
                if (d.ShowDialog(this) == DialogResult.OK)
                    target.Text = d.SelectedPath;
        };
        bar.SetBounds(17, 159, 541, 16);
        status.SetBounds(17, 189, 320, 60);
        status.Text = "准备就绪。";
        cancelButton.Text = "取消";
        cancelButton.SetBounds(361, 197, 88, 35);
        cancelButton.Enabled = false;
        cancelButton.Click += (s, e) => CancelRead();
        install.Text = "恢复文件";
        install.SetBounds(464, 197, 94, 35);
        install.Click += Start;
        Controls.AddRange(new Control[] { sourceLabel, source, selectImage, label, target, browse, bar, status, cancelButton, install });
        FormClosing += (s, e) =>
        {
            if (operation != null)
            {
                closeAfterCancel = true;
                e.Cancel = true;
                CancelRead();
            }
        };
    }

    void CancelRead()
    {
        if (operation != null)
        {
            operation.Cancel();
            cancelButton.Enabled = false;
            status.Text = "正在取消，等待当前读取返回…";
        }
    }

    async void Start(object sender, EventArgs e)
    {
        string input = source.Text.Trim(), parent = target.Text.Trim();
        bool drive = input.Length >= 2 && input.Length <= 3 && Char.IsLetter(input[0]) && input[1] == ':' && (input.Length == 2 || input[2] == '\\');
        if (parent.Length == 0 || (!drive && !input.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)))
        {
            status.Text = "请选择光驱盘符或成品 ISO，并填写安装位置。";
            return;
        }

        operation = new CancellationTokenSource();
        var token = operation.Token;
        source.Enabled = selectImage.Enabled = browse.Enabled = install.Enabled = target.Enabled = false;
        cancelButton.Enabled = true;
        bar.Value = 0;
        status.Text = "正在读取安装索引…";
        IProgress<int> updates = new Progress<int>(p =>
        {
            if (token.IsCancellationRequested)
                return;
            bar.Value = p;
                status.Text = p < 85 ? "正在读取并校验文件…" : p < 100 ? "正在解包…" : "恢复完成。";
        });
        bool finished = false;
        try
        {
            string path = await Task.Run(() =>
            {
                using (var reader = new DiscReader(drive ? null : input, drive ? input : null))
                {
                    DiscExtractor.ValidateMember(reader.Info.Title);
                    string destination = Path.Combine(parent, reader.Info.Title);
                    updates.Report(0);
                    DiscExtractor.Extract(reader, destination, updates.Report, token);
                    return destination;
                }
            });
            finished = true;
            MessageBox.Show(this, "已恢复到 " + path, "恢复完成");
        }
        catch (OperationCanceledException)
        {
            status.Text = "已取消恢复。";
        }
        catch (Exception ex)
        {
            var win = ex as System.ComponentModel.Win32Exception;
            if (drive && !elevated && win != null && win.NativeErrorCode == 5 && MessageBox.Show(this, "Windows 要求提升权限才能读取光驱。以管理员身份重新打开安装器？", "读取光驱", MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                try
                {
                    string args = "--elevated-drive " + input.Substring(0, 2) + " \"" + Path.Combine(Path.GetFullPath(parent), ".") + "\"";
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, args) { UseShellExecute = true, Verb = "runas" });
                    finished = true;
                }
                catch (Exception launchError)
                {
                    status.Text = launchError.Message;
                }
            }
            else
            {
                status.Text = "恢复未完成。";
                if (!token.IsCancellationRequested)
                    MessageBox.Show(this, ex.Message + (drive ? "\r\n\r\n可点“选择 ISO”从硬盘上的成品镜像恢复。" : ""), "恢复失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            operation.Dispose();
            operation = null;
            cancelButton.Enabled = false;
            source.Enabled = selectImage.Enabled = browse.Enabled = install.Enabled = target.Enabled = true;
            if (finished || closeAfterCancel)
                Close();
        }
    }
}
