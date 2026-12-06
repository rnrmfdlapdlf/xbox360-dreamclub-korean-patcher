using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DreamClubKoreanPatcher
{
    internal sealed class MainForm : Form
    {
        private const string HomePageUrl = "https://rnrmfdlapdlf.github.io/";

        private Panel dropPanel;
        private Label sourceStatusLabel;
        private Label titleUpdateStatusLabel;
        private Label dlcStatusLabel;
        private CheckBox karaokeAlwaysApproveCheckBox;
        private CheckBox karaokeNoScoreLossCheckBox;
        private CheckBox outputIsoCheckBox;
        private CheckBox outputGodCheckBox;
        private CheckBox outputXexCheckBox;
        private XboxButton patchButton;
        private ThemedProgressBar progressBar;
        private TextBox statusTextBox;

        private GameSource selectedSource;
        private string selectedTitleUpdatePath;
        private readonly List<string> selectedDlcFolders = new List<string>();
        // xextool.exe 6.3은 Assets\Tools에 함께 들어 있다.
        private readonly string bundledXexToolPath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, Path.Combine("Assets", Path.Combine("Tools", "xextool.exe")));
        private BackgroundWorker patchWorker;

        private sealed class PatchProgressUpdate
        {
            public PatchProgressUpdate(string message, bool appendToLog)
            {
                Message = message;
                AppendToLog = appendToLog;
            }

            public string Message { get; private set; }
            public bool AppendToLog { get; private set; }
        }

        public MainForm()
        {
            UiTheme.LoadTitleFont(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                Path.Combine("Assets", Path.Combine("Fonts", "title_Medium.ttf"))));

            Text = "드림클럽 한글 패치";
            Font = new Font("Malgun Gothic", 9F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = UiTheme.PageBackground;
            ForeColor = UiTheme.Text;
            MinimumSize = new Size(1000, 660);
            Size = new Size(1100, 680);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;

            TableLayoutPanel root = new TableLayoutPanel();
            root.ColumnCount = 3;
            root.RowCount = 3;
            root.Dock = DockStyle.Fill;
            root.Padding = new Padding(18, 16, 18, 14);
            root.BackColor = BackColor;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110F));

            dropPanel = BuildDropPanel();
            root.Controls.Add(dropPanel, 0, 0);

            Panel optionsPanel = BuildOptionsPanel();
            root.Controls.Add(optionsPanel, 1, 0);

            Panel buttonPanel = BuildPatchButtonPanel();
            root.Controls.Add(buttonPanel, 2, 0);

            progressBar = new ThemedProgressBar();
            progressBar.Dock = DockStyle.Fill;
            progressBar.Margin = new Padding(0, 0, 0, 4);
            progressBar.Minimum = 0;
            progressBar.Maximum = 100;
            progressBar.Value = 0;
            root.Controls.Add(progressBar, 0, 1);
            root.SetColumnSpan(progressBar, 3);

            CardPanel statusCard = new CardPanel();
            statusCard.Dock = DockStyle.Fill;
            statusCard.Margin = new Padding(0);
            statusCard.Padding = new Padding(14, 10, 10, 16);

            statusTextBox = new TextBox();
            statusTextBox.Dock = DockStyle.Fill;
            statusTextBox.BorderStyle = BorderStyle.None;
            statusTextBox.BackColor = UiTheme.CardBackground;
            statusTextBox.ForeColor = UiTheme.Text;
            statusTextBox.ReadOnly = true;
            statusTextBox.Multiline = true;
            statusTextBox.ScrollBars = ScrollBars.Vertical;
            statusTextBox.WordWrap = false;
            statusTextBox.ShortcutsEnabled = true;
            statusTextBox.TabStop = true;
            statusTextBox.Text = String.Join(Environment.NewLine, new string[]
            {
                "원본 게임(ISO 파일 / XEX 폴더 / GOD 폴더)을 넣고 [한글 패치] 버튼을 눌러 주세요.",
                "TU 파일을 함께 넣으면 타이틀 업데이트가 자동으로 반영됩니다.",
                "DLC 폴더를 함께 넣으면 DLC도 패치합니다."
            });
            statusCard.Controls.Add(statusTextBox);
            root.Controls.Add(statusCard, 0, 2);
            root.SetColumnSpan(statusCard, 3);

            // Dock 순서: 위쪽 막대를 먼저 붙이고, 본문(Fill)은 맨 앞으로 가져와 남은 공간을 채운다.
            Controls.Add(BuildTopBar());
            Controls.Add(root);
            root.BringToFront();

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            UpdateFileStatusDisplay();
        }

        private Panel BuildTopBar()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 60;
            bar.BackColor = UiTheme.TopBarBackground;
            bar.Padding = new Padding(22, 0, 18, 3);
            bar.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (SolidBrush line = new SolidBrush(UiTheme.TopBarLine))
                {
                    e.Graphics.FillRectangle(line, 0, bar.Height - 3, bar.Width, 3);
                }
            };

            BrandTitle brandTitle = new BrandTitle("드림클럽 한글패치", BuildVersion());
            brandTitle.Dock = DockStyle.Left;
            brandTitle.Width = 520;
            brandTitle.BackColor = bar.BackColor;
            bar.Controls.Add(brandTitle);

            XboxButton homePageButton = new XboxButton("배포 사이트", XboxButtonBadge.Y, 11.5F);
            homePageButton.Secondary = true;
            homePageButton.Size = new Size(160, 42);
            homePageButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            homePageButton.Click += OnHomePageButtonClick;
            bar.Controls.Add(homePageButton);
            bar.Resize += delegate
            {
                homePageButton.Location = new Point(
                    bar.ClientSize.Width - bar.Padding.Right - homePageButton.Width,
                    (bar.ClientSize.Height - bar.Padding.Bottom - homePageButton.Height) / 2);
            };

            return bar;
        }

        // 빌드할 때 만든 버전(예: v261206)을 읽는다.
        private static string BuildVersion()
        {
            var attribute = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                typeof(MainForm).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return attribute == null ? String.Empty : attribute.InformationalVersion;
        }

        private void OnHomePageButtonClick(object sender, EventArgs e)
        {
            try
            {
                Process.Start(HomePageUrl);
            }
            catch (Exception ex)
            {
                SetStatus("배포 사이트를 열 수 없습니다: " + HomePageUrl + Environment.NewLine + ex.Message);
            }
        }

        private Panel BuildDropPanel()
        {
            CardPanel panel = new CardPanel();
            panel.AllowDrop = true;
            panel.Dock = DockStyle.Fill;
            panel.Margin = new Padding(0, 0, 14, 14);
            panel.Cursor = Cursors.Hand;

            TableLayoutPanel inner = new TableLayoutPanel();
            inner.ColumnCount = 1;
            inner.RowCount = 7;
            inner.Dock = DockStyle.Fill;
            inner.BackColor = UiTheme.CardBackground;
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 12F));
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 130F));
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 18F));
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
            inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            panel.Controls.Add(inner);
            panel.Controls.Add(new PillLabel("원본 파일"));

            DropZone dropZone = new DropZone(
                "게임 파일과 TU 파일을 여기에 드래그 & 드롭",
                "ISO 파일 · XEX 폴더 · GOD 폴더 지원 (클릭해서 파일 선택)");
            dropZone.Dock = DockStyle.Fill;
            dropZone.Margin = new Padding(0);
            inner.Controls.Add(dropZone, 0, 1);

            sourceStatusLabel = CreateFileStatusLabel();
            inner.Controls.Add(sourceStatusLabel, 0, 3);

            titleUpdateStatusLabel = CreateFileStatusLabel();
            inner.Controls.Add(titleUpdateStatusLabel, 0, 4);

            dlcStatusLabel = CreateFileStatusLabel();
            inner.Controls.Add(dlcStatusLabel, 0, 5);

            AttachDropPanelHandlers(panel);

            return panel;
        }

        private Label CreateFileStatusLabel()
        {
            Label label = new Label();
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.AutoEllipsis = true;
            label.UseMnemonic = false;
            label.Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            label.BackColor = UiTheme.CardBackground;
            label.Margin = new Padding(0);
            return label;
        }

        private void AttachDropPanelHandlers(Control control)
        {
            control.AllowDrop = true;
            control.Click += OnDropPanelClick;
            control.DragEnter += OnDragEnter;
            control.DragDrop += OnDragDrop;
            foreach (Control child in control.Controls)
            {
                AttachDropPanelHandlers(child);
            }
        }

        private Panel BuildOptionsPanel()
        {
            CardPanel panel = new CardPanel();
            panel.Dock = DockStyle.Fill;
            panel.Margin = new Padding(0, 0, 14, 14);

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.ColumnCount = 1;
            layout.RowCount = 9;
            layout.Dock = DockStyle.Fill;
            layout.BackColor = UiTheme.CardBackground;
            float sectionHeight = 28F;
            float sectionWithDividerHeight = sectionHeight + SectionLabel.DividerSpace;
            float optionHeight = 26F;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 4F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, sectionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, sectionWithDividerHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, optionHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            panel.Controls.Add(layout);
            panel.Controls.Add(new PillLabel("패치 옵션"));

            layout.Controls.Add(CreateSectionLabel("치트", false), 0, 1);

            karaokeAlwaysApproveCheckBox = CreateOptionCheckBox("가라오케 항상 승인");
            layout.Controls.Add(karaokeAlwaysApproveCheckBox, 0, 2);

            karaokeNoScoreLossCheckBox = CreateOptionCheckBox("가라오케 일치율 감소 방지");
            layout.Controls.Add(karaokeNoScoreLossCheckBox, 0, 3);

            layout.Controls.Add(CreateSectionLabel("출력 형식", true), 0, 4);

            // 출력 형식은 여러 개를 함께 고를 수 있다.
            outputIsoCheckBox = CreateOptionCheckBox("ISO");
            outputIsoCheckBox.Checked = true;
            layout.Controls.Add(outputIsoCheckBox, 0, 5);

            outputGodCheckBox = CreateOptionCheckBox("GOD (Games on Demand)");
            layout.Controls.Add(outputGodCheckBox, 0, 6);

            outputXexCheckBox = CreateOptionCheckBox("XEX (폴더 추출형)");
            layout.Controls.Add(outputXexCheckBox, 0, 7);

            return panel;
        }

        private SectionLabel CreateSectionLabel(string text, bool drawDivider)
        {
            SectionLabel label = new SectionLabel(text, drawDivider);
            label.Dock = DockStyle.Fill;
            label.Margin = new Padding(0);
            return label;
        }

        private CheckBox CreateOptionCheckBox(string text)
        {
            CheckBox checkBox = new CheckBox();
            checkBox.Anchor = AnchorStyles.Left;
            checkBox.AutoSize = true;
            checkBox.Text = text;
            checkBox.ForeColor = UiTheme.Text;
            checkBox.BackColor = UiTheme.CardBackground;
            checkBox.Margin = new Padding(4, 0, 0, 0);
            return checkBox;
        }

        private Panel BuildPatchButtonPanel()
        {
            Panel panel = new Panel();
            panel.BackColor = BackColor;
            panel.Dock = DockStyle.Fill;
            panel.Margin = new Padding(0, 0, 0, 14);

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.Dock = DockStyle.Fill;
            layout.BackColor = BackColor;
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            panel.Controls.Add(layout);

            patchButton = new XboxButton("한글 패치", XboxButtonBadge.A, 15F);
            patchButton.Anchor = AnchorStyles.None;
            patchButton.Size = new Size(190, 64);
            patchButton.Enabled = false;
            patchButton.Click += OnPatchButtonClick;
            layout.Controls.Add(patchButton, 0, 1);

            return panel;
        }

        private void OnDropPanelClick(object sender, EventArgs e)
        {
            if (patchWorker != null && patchWorker.IsBusy)
            {
                return;
            }

            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "원본 게임 및 TU 파일 선택 (XEX는 default.xex, GOD는 헤더 파일 선택)";
                dialog.Filter = "지원 파일 (*.iso; default.xex; GOD 헤더; TU*)|*.iso;default.xex;*.;TU*;*.xexp;*.tu|ISO files (*.iso)|*.iso|XEX (default.xex)|default.xex|All files (*.*)|*.*";
                dialog.Multiselect = true;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SelectRelatedFiles(dialog.FileNames);
                }
            }
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            string[] paths = TryGetDroppedFiles(e);
            e.Effect = HasSupportedFile(paths) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            if (patchWorker != null && patchWorker.IsBusy)
            {
                return;
            }

            string[] paths = TryGetDroppedFiles(e);
            if (!HasSupportedFile(paths))
            {
                SetStatus("지원하는 원본 게임(ISO 파일 / XEX 폴더 / GOD 폴더), TU 파일 또는 DLC 폴더를 넣어 주세요.");
                return;
            }

            SelectRelatedFiles(paths);
        }

        private static string[] TryGetDroppedFiles(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return null;
            }

            return e.Data.GetData(DataFormats.FileDrop) as string[];
        }

        private static bool HasSupportedFile(string[] paths)
        {
            if (paths == null)
            {
                return false;
            }

            // 폴더는 원본 게임이 아니면 DLC 폴더로 받는다.
            return paths.Any(path => Directory.Exists(path) || GameSource.TryDetect(path) != null || IsTitleUpdatePath(path));
        }

        // default.xex나 GOD 헤더, DLC도 TU와 같은 매직을 쓰므로, 원본 게임이나 DLC로 판별되면 TU가 아니다.
        private static bool IsTitleUpdatePath(string path)
        {
            if (String.IsNullOrEmpty(path) || !File.Exists(path) || GameSource.TryDetect(path) != null)
            {
                return false;
            }

            try
            {
                return TitleUpdatePackage.IsPackage(path) && !DlcPatcher.IsDlc(path);
            }
            catch
            {
                return false;
            }
        }

        private void SelectRelatedFiles(string[] paths)
        {
            int unsupportedCount = 0;
            foreach (string path in paths)
            {
                GameSource source = GameSource.TryDetect(path);
                if (source != null)
                {
                    selectedSource = source;
                }
                else if (Directory.Exists(path))
                {
                    string folder = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
                    if (!selectedDlcFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    {
                        selectedDlcFolders.Add(folder);
                    }
                }
                else if (IsTitleUpdatePath(path))
                {
                    selectedTitleUpdatePath = path;
                }
                else
                {
                    unsupportedCount++;
                }
            }

            progressBar.Value = 0;
            UpdateFileStatusDisplay();
            int readyCount = (HasSelectedSource() ? 1 : 0)
                + (IsTitleUpdatePath(selectedTitleUpdatePath) ? 1 : 0)
                + selectedDlcFolders.Count;
            if (unsupportedCount > 0)
            {
                SetStatus(String.Format("파일 {0}개 준비됨, 지원하지 않는 파일 {1}개 제외", readyCount, unsupportedCount));
            }
            else
            {
                SetStatus(String.Format("파일 {0}개 준비됨", readyCount));
            }
        }

        private void UpdateFileStatusDisplay()
        {
            SetSourceStatus();
            SetFileStatus(titleUpdateStatusLabel, "(옵션) TU파일", selectedTitleUpdatePath);
            SetDlcStatus();

            bool workerBusy = patchWorker != null && patchWorker.IsBusy;
            bool hasXexTool = File.Exists(bundledXexToolPath);
            bool hasTitleUpdate = IsTitleUpdatePath(selectedTitleUpdatePath);
            if (patchButton != null)
            {
                // DLC만 패치할 때는 원본 게임이 필요 없다. TU는 원본 게임에만 쓰므로 그때는 막는다.
                bool canPatchGame = HasSelectedSource() && hasXexTool;
                bool canPatchDlcOnly = !HasSelectedSource() && selectedDlcFolders.Count > 0 && !hasTitleUpdate;
                patchButton.Enabled = (canPatchGame || canPatchDlcOnly) && !workerBusy;
            }
        }

        private bool HasSelectedSource()
        {
            return selectedSource != null && selectedSource.Exists();
        }

        private void SetSourceStatus()
        {
            if (HasSelectedSource())
            {
                sourceStatusLabel.Text = "✅ 원본 게임 [" + selectedSource.KindLabel + "]  —  " + selectedSource.DisplayName;
                sourceStatusLabel.ForeColor = UiTheme.Ready;
            }
            else
            {
                sourceStatusLabel.Text = "❌ (필수) 원본 게임 (ISO / XEX / GOD)";
                sourceStatusLabel.ForeColor = UiTheme.Missing;
            }
        }

        private void SetDlcStatus()
        {
            if (selectedDlcFolders.Count > 0)
            {
                dlcStatusLabel.Text = "✅ (옵션) DLC 폴더  —  " + String.Join(", ", selectedDlcFolders.Select(Path.GetFileName).ToArray());
                dlcStatusLabel.ForeColor = UiTheme.Ready;
            }
            else
            {
                dlcStatusLabel.Text = "○ (옵션) DLC 폴더";
                dlcStatusLabel.ForeColor = UiTheme.SubText;
            }
        }

        private static void SetFileStatus(Label label, string caption, string path)
        {
            if (File.Exists(path))
            {
                label.Text = "✅ " + caption + "  —  " + Path.GetFileName(path);
                label.ForeColor = UiTheme.Ready;
            }
            else
            {
                label.Text = "○ " + caption;
                label.ForeColor = UiTheme.SubText;
            }
        }

        private void OnPatchButtonClick(object sender, EventArgs e)
        {
            bool patchGame = HasSelectedSource();
            if (!patchGame && selectedDlcFolders.Count == 0)
            {
                SetStatus("패치할 원본 게임(ISO / XEX / GOD)을 먼저 넣어 주세요.");
                return;
            }

            PatchRequest request = null;
            if (patchGame)
            {
                if (!outputIsoCheckBox.Checked && !outputGodCheckBox.Checked && !outputXexCheckBox.Checked)
                {
                    SetStatus("출력 형식을 하나 이상 선택해 주세요.");
                    return;
                }

                string detectedXexToolVersion;
                if (!XexToolValidator.IsSupported(bundledXexToolPath, out detectedXexToolVersion))
                {
                    SetStatus(String.IsNullOrEmpty(detectedXexToolVersion)
                        ? "내장 xextool.exe 6.3을 확인할 수 없습니다. Assets\\Tools 폴더를 확인해 주세요."
                        : "내장 xextool.exe가 6.3 버전이 아닙니다. 감지된 버전: " + detectedXexToolVersion);
                    return;
                }

                request = new PatchRequest();
                request.Source = selectedSource;
                request.XexToolPath = bundledXexToolPath;
                // TU 파일을 넣었으면 타이틀 업데이트를 항상 반영한다.
                request.TitleUpdatePath = IsTitleUpdatePath(selectedTitleUpdatePath) ? selectedTitleUpdatePath : null;
                request.KaraokeAlwaysApprove = karaokeAlwaysApproveCheckBox.Checked;
                request.KaraokeNoScoreLoss = karaokeNoScoreLossCheckBox.Checked;
                request.OutputIso = outputIsoCheckBox.Checked;
                request.OutputGod = outputGodCheckBox.Checked;
                request.OutputXex = outputXexCheckBox.Checked;
            }

            string[] dlcFolders = selectedDlcFolders.ToArray();
            SetControlsEnabled(false);
            progressBar.Value = 0;
            SetStatus("패치 실행 중...");

            patchWorker = new BackgroundWorker();
            patchWorker.WorkerReportsProgress = true;
            patchWorker.DoWork += delegate(object workerSender, DoWorkEventArgs workerArgs)
            {
                RunPatches((BackgroundWorker)workerSender, request, dlcFolders);
            };
            patchWorker.ProgressChanged += delegate(object workerSender, ProgressChangedEventArgs progressArgs)
            {
                if (progressArgs.ProgressPercentage >= 0)
                {
                    progressBar.Value = Math.Min(progressBar.Maximum, progressArgs.ProgressPercentage);
                }
                PatchProgressUpdate update = progressArgs.UserState as PatchProgressUpdate;
                if (update != null && update.AppendToLog)
                {
                    AppendStatus(update.Message);
                }
            };
            patchWorker.RunWorkerCompleted += delegate(object workerSender, RunWorkerCompletedEventArgs completedArgs)
            {
                SetControlsEnabled(true);
                UpdateFileStatusDisplay();
                if (completedArgs.Error != null)
                {
                    AppendStatus("오류: " + completedArgs.Error.Message);
                }
            };
            patchWorker.RunWorkerAsync();
        }

        private void SetControlsEnabled(bool enabled)
        {
            dropPanel.Enabled = enabled;
            karaokeAlwaysApproveCheckBox.Enabled = enabled;
            karaokeNoScoreLossCheckBox.Enabled = enabled;
            outputIsoCheckBox.Enabled = enabled;
            outputGodCheckBox.Enabled = enabled;
            outputXexCheckBox.Enabled = enabled;
            if (!enabled)
            {
                patchButton.Enabled = false;
            }
        }

        // 원본 게임을 먼저 패치하고, DLC 폴더가 있으면 이어서 하나씩 패치한다.
        // 전체 진행률은 작업 수(게임 1 + DLC 폴더 수)로 나눠서 보여 준다.
        private static void RunPatches(BackgroundWorker worker, PatchRequest request, string[] dlcFolders)
        {
            string applicationRoot = AppDomain.CurrentDomain.BaseDirectory;
            int totalJobs = dlcFolders.Length + (request != null ? 1 : 0);
            List<string> failures = new List<string>();

            if (request != null)
            {
                PatchRunner runner = new PatchRunner(applicationRoot);
                runner.LogReceived += delegate(string line) { ReportStage(worker, -1, line); };
                runner.ProgressChanged += delegate(int value) { Report(worker, value / totalJobs, null); };
                try
                {
                    IList<string> outputs = runner.Run(request);
                    ReportStage(worker, 100 / totalJobs, "완료: " + String.Join(", ", outputs.ToArray()));
                }
                catch (Exception error)
                {
                    ReportStage(worker, 0, "오류: " + error.Message);
                    failures.Add("원본 게임");
                }
            }

            if (dlcFolders.Length > 0)
            {
                DlcPatcher dlcPatcher = new DlcPatcher(applicationRoot, delegate(string line) { ReportStage(worker, -1, line); });
                int finishedJobs = request != null ? 1 : 0;
                foreach (string folder in dlcFolders)
                {
                    int jobIndex = finishedJobs;
                    try
                    {
                        string output = dlcPatcher.RunFolder(folder, delegate(int value)
                        {
                            Report(worker, (jobIndex * 100 + value) / totalJobs, null);
                        });
                        ReportStage(worker, (jobIndex + 1) * 100 / totalJobs, "DLC 완료: " + output);
                    }
                    catch (Exception error)
                    {
                        ReportStage(worker, (jobIndex + 1) * 100 / totalJobs, "DLC 오류: " + Path.GetFileName(folder) + " - " + error.Message);
                        failures.Add(Path.GetFileName(folder));
                    }
                    finishedJobs++;
                }
            }

            if (failures.Count > 0)
            {
                throw new InvalidOperationException("실패한 항목이 있습니다: " + String.Join(", ", failures.ToArray()));
            }
        }

        // percent가 0보다 작으면 진행 막대는 그대로 두고 로그만 남긴다.
        private static void Report(BackgroundWorker worker, int percent, string message)
        {
            worker.ReportProgress(Math.Max(0, percent), new PatchProgressUpdate(message, false));
        }

        private static void ReportStage(BackgroundWorker worker, int percent, string message)
        {
            worker.ReportProgress(percent < 0 ? -1 : percent, new PatchProgressUpdate(message, true));
        }

        private void SetStatus(string message)
        {
            statusTextBox.Text = message;
            statusTextBox.SelectionStart = statusTextBox.TextLength;
            statusTextBox.SelectionLength = 0;
            statusTextBox.ScrollToCaret();
        }

        private void AppendStatus(string message)
        {
            if (String.IsNullOrEmpty(message))
            {
                return;
            }

            string[] lines = statusTextBox.Lines;
            if (lines.Length > 0 && String.Equals(lines[lines.Length - 1], message, StringComparison.Ordinal))
            {
                return;
            }

            if (statusTextBox.TextLength > 0)
            {
                statusTextBox.AppendText(Environment.NewLine);
            }
            statusTextBox.AppendText(message);
            statusTextBox.SelectionStart = statusTextBox.TextLength;
            statusTextBox.SelectionLength = 0;
            statusTextBox.ScrollToCaret();
        }
    }
}
