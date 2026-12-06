using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace DreamClubKoreanPatcher
{
    // 한 번의 게임 패치에 필요한 입력과 선택한 옵션.
    internal sealed class PatchRequest
    {
        public GameSource Source;
        public string XexToolPath;
        public string TitleUpdatePath;
        public bool KaraokeAlwaysApprove;
        public bool KaraokeNoScoreLoss;
        public bool OutputIso;
        public bool OutputGod;
        public bool OutputXex;
    }

    internal sealed class PatchRunner
    {
        private const string WorkMarkerName = ".dckp-temp";

        public event Action<string> LogReceived;
        public event Action<int> ProgressChanged;

        private readonly string applicationRoot;
        private readonly string fontsRoot;
        private readonly string toolsRoot;

        public PatchRunner(string applicationRoot)
        {
            this.applicationRoot = applicationRoot;
            fontsRoot = Path.Combine(applicationRoot, "Assets", "Fonts");
            toolsRoot = Path.Combine(applicationRoot, "Assets", "Tools");
        }

        // 원본(ISO / XEX 폴더 / GOD)을 패치해 고른 형식으로 원본 옆에 저장하고, 만든 결과물 경로를 돌려준다.
        public IList<string> Run(PatchRequest request)
        {
            GameSource source = request.Source;
            if (source == null || !source.Exists())
                throw new FileNotFoundException("선택한 원본 게임이 존재하지 않습니다.", source == null ? null : source.Path);
            if (!request.OutputIso && !request.OutputGod && !request.OutputXex)
                throw new InvalidOperationException("출력 형식을 하나 이상 선택해 주세요.");

            string exiso = Path.Combine(toolsRoot, "exiso.exe");
            string iso2god = Path.Combine(toolsRoot, "iso2god.exe");
            RequireFile(exiso, "XISO 도구");
            if (request.OutputGod) RequireFile(iso2god, "GOD 변환 도구");
            RequireFile(Path.Combine(fontsRoot, "title_Medium.ttf"), "글꼴 에셋");
            RequireFile(Path.Combine(fontsRoot, "title_Bold.ttf"), "글꼴 에셋");
            RequireFile(Path.Combine(fontsRoot, "Gaegu-Regular.ttf"), "취한 상태 글꼴");
            RequireFile(Path.Combine(fontsRoot, "NotoSansKR-Regular.ttf"), "보완 글꼴");
            RequireFile(request.XexToolPath, "xextool.exe");
            ReportProgress(2);

            // 결과물 이름은 시작할 때 비어 있는 이름으로 고른다. 실패하면 이 경로에 남은 것만 지운다.
            string outputDirectory = source.OutputDirectory;
            string baseName = source.BaseName;
            string workName = baseName + "_patcher_work";
            string workRoot = GetAvailablePath(Path.Combine(outputDirectory, workName), "");
            string isoPath = null;
            if (request.OutputIso)
                isoPath = GetAvailablePath(Path.Combine(outputDirectory, baseName + "_repacked"), ".iso");
            else if (request.OutputGod)
                isoPath = Path.Combine(workRoot, baseName + "_repacked.iso");
            string godDirectory = request.OutputGod
                ? GetAvailablePath(Path.Combine(outputDirectory, baseName + "_GOD"), "") : null;
            string xexDirectory = request.OutputXex
                ? GetAvailablePath(Path.Combine(outputDirectory, baseName + "_XEX"), "") : null;

            string cleanupToken = Guid.NewGuid().ToString("N");
            CreateWorkFolder(workRoot, cleanupToken);
            try
            {
                string gameRoot = Path.Combine(workRoot, "game");
                PrepareGame(source, exiso, workRoot, gameRoot);
                ReportProgress(25);

                Log("게임 버전 확인 중...");
                RunProcess(request.XexToolPath,
                    Quote("-l") + " " + Quote(Path.Combine(gameRoot, "default.xex")),
                    applicationRoot, true);
                uint[] gameInfo = TitleUpdatePackage.ExecutionInfo(Path.Combine(gameRoot, "default.xex"));
                if (gameInfo[3] != 0x445007F0)
                    throw new InvalidDataException("XBOX 360 드림클럽 본편이 아닙니다. 패치하지 않은 원본 게임(ISO 파일 / XEX 폴더 / GOD 폴더)을 넣어 주세요.");
                string referenceXex = null;
                if (!String.IsNullOrEmpty(request.TitleUpdatePath))
                    referenceXex = ApplyTitleUpdate(gameRoot, request.XexToolPath, request.TitleUpdatePath, workRoot, gameInfo);
                else
                    Log("TU 미선택: 원본 게임에 한국어 패치를 적용합니다.");
                ReportProgress(30);

                // 파이프라인 진행률(45~99)을 전체 진행률 30~84로 옮긴다.
                PatchPipeline pipeline = new PatchPipeline(
                    applicationRoot,
                    Log,
                    delegate(int value) { ReportProgress(Math.Max(30, value - 15)); },
                    delegate
                    {
                        Log("번역된 파일로 ISO 만드는 중...");
                        ReportProgress(85);
                    });
                string stagingRoot = pipeline.RunWithReference(
                    gameRoot, request.XexToolPath, isoPath,
                    Path.Combine(workRoot, "patch"), referenceXex,
                    request.KaraokeAlwaysApprove, request.KaraokeNoScoreLoss);

                List<string> outputs = new List<string>();
                if (request.OutputIso) outputs.Add(isoPath);

                if (request.OutputGod)
                {
                    Log("ISO를 GOD 형식으로 변환 중...");
                    ReportProgress(90);
                    Directory.CreateDirectory(godDirectory);
                    RunProcess(iso2god, Quote(isoPath) + " " + Quote(godDirectory), toolsRoot, true);
                    if (Directory.GetFiles(godDirectory, "*", SearchOption.AllDirectories).Length == 0)
                        throw new InvalidOperationException("GOD 변환 결과가 비어 있습니다.");
                    outputs.Add(godDirectory);
                }

                if (request.OutputXex)
                {
                    // 작업 폴더와 결과 폴더가 같은 드라이브라 복사 없이 옮겨진다.
                    Log("XEX 폴더 저장 중...");
                    ReportProgress(96);
                    Directory.Move(stagingRoot, xexDirectory);
                    RequireFile(Path.Combine(xexDirectory, "default.xex"), "XEX 폴더의 default.xex");
                    outputs.Add(xexDirectory);
                }

                Log("임시 작업 폴더 정리 중...");
                ReportProgress(99);
                DeleteWorkFolder(workRoot, outputDirectory, workName, cleanupToken);
                ReportProgress(100);
                return outputs;
            }
            catch
            {
                // 이번 실행에서 만든 작업 폴더와 덜 만들어진 결과물만 지우고, 원래 오류를 그대로 알린다.
                Log("오류가 발생해 임시 파일을 정리하는 중...");
                TryCleanUp(delegate { DeleteWorkFolder(workRoot, outputDirectory, workName, cleanupToken); });
                if (request.OutputIso)
                    TryCleanUp(delegate { if (File.Exists(isoPath)) File.Delete(isoPath); });
                TryCleanUp(delegate { DeleteOutputFolder(godDirectory); });
                TryCleanUp(delegate { DeleteOutputFolder(xexDirectory); });
                throw;
            }
        }

        // 원본 게임을 작업 폴더의 game 폴더에 풀어 놓는다. 원본은 건드리지 않는다.
        private void PrepareGame(GameSource source, string exiso, string workRoot, string gameRoot)
        {
            Stopwatch watch = Stopwatch.StartNew();
            switch (source.Kind)
            {
                case GameSourceKind.XexFolder:
                    Log("원본 XEX 폴더 복사 중...");
                    CopyDirectory(source.Path, gameRoot);
                    break;

                case GameSourceKind.God:
                    Log("원본 GOD를 ISO로 복원 중...");
                    string godIso = Path.Combine(workRoot, "source_from_god.iso");
                    GodImageReader.WriteIso(source.GodDataDirectory, godIso, delegate(int done, int total)
                    {
                        ReportProgress(5 + 10 * done / total);
                    });
                    ExtractIso(exiso, godIso, gameRoot);
                    File.Delete(godIso);
                    break;

                default:
                    ExtractIso(exiso, source.Path, gameRoot);
                    break;
            }

            if (!File.Exists(Path.Combine(gameRoot, "default.xex")))
                throw new InvalidDataException("원본 게임에서 default.xex를 찾을 수 없습니다.");
            Log("원본 준비 완료 (" + watch.Elapsed.TotalSeconds.ToString("0.0") + "초)");
        }

        private void ExtractIso(string exiso, string isoPath, string gameRoot)
        {
            Log("원본 ISO 해제 중...");
            ReportProgress(16);
            string listing = RunProcess(exiso, Quote("-l") + " " + Quote(isoPath), applicationRoot, true);
            if (listing.IndexOf("default.xex", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidDataException("선택한 ISO에서 default.xex를 찾지 못했습니다.");
            Directory.CreateDirectory(gameRoot);
            RunProcess(exiso,
                Quote("-q") + " " + Quote("-d") + " " + Quote(gameRoot) + " " + Quote("-x") + " " + Quote(isoPath),
                applicationRoot, true);
        }

        private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (string file in Directory.GetFiles(sourceDirectory))
            {
                string destination = Path.Combine(destinationDirectory, Path.GetFileName(file));
                File.Copy(file, destination);
                File.SetAttributes(destination, FileAttributes.Normal);
            }
            foreach (string directory in Directory.GetDirectories(sourceDirectory))
                CopyDirectory(directory, Path.Combine(destinationDirectory, Path.GetFileName(directory)));
        }

        private string ApplyTitleUpdate(string gameRoot, string xexTool, string path, string workRoot, uint[] originalInfo)
        {
            Log("선택한 TU를 검증합니다: " + Path.GetFileName(path));
            TitleUpdatePackage package = TitleUpdatePackage.Read(path);
            if (package.TitleId != 0 && (package.TitleId != originalInfo[3] || package.MediaId != originalInfo[0]))
                throw new InvalidDataException("TU의 게임 또는 미디어 ID가 원본 게임과 다릅니다.");
            string directory = Path.Combine(workRoot, "title_update");
            Directory.CreateDirectory(directory);
            string reference = Path.Combine(directory, "original_default.xex");
            File.Copy(Path.Combine(gameRoot, "default.xex"), reference, false);
            // Preflight every entry: do not silently ignore unsupported update payloads.
            foreach (var entry in package.Files)
            {
                if (!String.Equals(entry.Key, "default.xexp", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("이 TU에는 추가 갱신 파일이 있어 호환성 확인이 필요합니다: " + entry.Key);
            }
            string delta = Path.Combine(directory, "default.xexp"), output = Path.Combine(directory, "updated_default.xex");
            File.WriteAllBytes(delta, package.Files["default.xexp"]);
            RunProcess(xexTool, "-u -p " + Quote(delta) + " -o " + Quote(output) + " " + Quote(reference), directory, false);
            uint[] updatedInfo = TitleUpdatePackage.ExecutionInfo(output);
            if (updatedInfo[0] != originalInfo[0] || updatedInfo[3] != originalInfo[3] || updatedInfo[1] <= originalInfo[1])
                throw new InvalidDataException("TU 반영 결과의 게임·미디어·버전 정보가 올바르지 않습니다.");
            File.Copy(output, Path.Combine(gameRoot, "default.xex"), true);
            Log("TU 반영 완료 (실행 버전 0x" + updatedInfo[1].ToString("X8") + "). 한국어 패치 위치를 확인합니다.");
            return reference;
        }

        private string RunProcess(string fileName, string arguments, string workingDirectory, bool suppressOutput)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = fileName;
            startInfo.Arguments = arguments;
            startInfo.WorkingDirectory = workingDirectory;
            startInfo.UseShellExecute = false;
            startInfo.CreateNoWindow = true;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.StandardOutputEncoding = Encoding.UTF8;
            startInfo.StandardErrorEncoding = Encoding.UTF8;

            StringBuilder output = new StringBuilder();
            using (Process process = new Process())
            {
                process.StartInfo = startInfo;
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (output) output.AppendLine(e.Data);
                    if (!suppressOutput) Log(e.Data);
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (output) output.AppendLine(e.Data);
                    if (!suppressOutput) Log(e.Data);
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    if (suppressOutput && output.Length != 0)
                        Log(output.ToString().TrimEnd());
                    throw new InvalidOperationException(
                        Path.GetFileName(fileName) + " 실행 실패 (종료 코드 " + process.ExitCode + ")");
                }
            }
            return output.ToString();
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        // desiredPath + extension이 이미 있으면 _1, _2 ... 를 붙여 비어 있는 이름을 찾는다.
        private static string GetAvailablePath(string desiredPath, string extension)
        {
            string candidate = desiredPath + extension;
            for (int index = 1; File.Exists(candidate) || Directory.Exists(candidate); index++)
            {
                if (index >= 1000) throw new IOException("사용할 수 있는 결과물 이름을 찾지 못했습니다: " + desiredPath);
                candidate = desiredPath + "_" + index + extension;
            }
            return candidate;
        }

        private static void CreateWorkFolder(string workRoot, string cleanupToken)
        {
            Directory.CreateDirectory(workRoot);
            File.WriteAllText(Path.Combine(workRoot, WorkMarkerName), cleanupToken, new UTF8Encoding(false));
        }

        // 원본 폴더 바로 아래, 예상한 이름, 이번 실행의 표식 파일, 재분석 지점 없음을 모두 확인한 뒤에만 지운다.
        private static void DeleteWorkFolder(string workRoot, string outputDirectory, string expectedName, string cleanupToken)
        {
            DirectoryInfo work = new DirectoryInfo(Path.GetFullPath(workRoot));
            if (!work.Exists) return;
            if (work.Parent == null || !String.Equals(
                    work.Parent.FullName.TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("임시 작업 폴더가 원본 폴더 바로 아래에 있지 않습니다.");
            if (!IsNumberedName(work.Name, expectedName))
                throw new InvalidOperationException("임시 작업 폴더 이름이 예상한 형식과 다릅니다.");
            string marker = Path.Combine(work.FullName, WorkMarkerName);
            if (!File.Exists(marker) || !String.Equals(File.ReadAllText(marker, Encoding.UTF8), cleanupToken, StringComparison.Ordinal))
                throw new IOException("패처가 만든 임시 폴더인지 확인할 수 없습니다.");
            DeleteTree(work.FullName);
        }

        private static void DeleteOutputFolder(string directory)
        {
            if (directory != null && Directory.Exists(directory))
                DeleteTree(directory);
        }

        private static void DeleteTree(string directory)
        {
            EnsureNoReparsePoints(directory);
            foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, true);
        }

        private static void EnsureNoReparsePoints(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("폴더에 재분석 지점이 있어 안전하게 삭제할 수 없습니다: " + directory);
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("폴더에 재분석 지점이 있어 안전하게 삭제할 수 없습니다: " + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                    EnsureNoReparsePoints(entry);
            }
        }

        // name이 expectedName 또는 expectedName_숫자 인지 확인한다.
        private static bool IsNumberedName(string name, string expectedName)
        {
            if (String.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = expectedName + "_";
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string suffix = name.Substring(prefix.Length);
            return suffix.Length > 0 && suffix.All(Char.IsDigit);
        }

        // 정리 중에 생긴 오류가 원래 오류를 가리지 않도록 삼킨다.
        private static void TryCleanUp(Action cleanUp)
        {
            try { cleanUp(); }
            catch (Exception) { }
        }

        private static void RequireFile(string path, string description)
        {
            if (String.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException(description + " 파일이 없습니다.", path);
        }

        private void Log(string message)
        {
            if (message == null) return;
            message = String.Join(Environment.NewLine, message.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Where(line => !line.Contains("DO NOT load as a PE or EXE file as the format is not valid")));
            if (String.IsNullOrWhiteSpace(message)) return;
            Action<string> handler = LogReceived;
            if (handler != null) handler(message);
        }

        private void ReportProgress(int value)
        {
            Action<int> handler = ProgressChanged;
            if (handler != null) handler(Math.Max(0, Math.Min(100, value)));
        }
    }
}
