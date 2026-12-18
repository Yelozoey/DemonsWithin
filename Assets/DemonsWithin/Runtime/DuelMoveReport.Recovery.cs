using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        private const string PendingExtension = ".pending";
        private static string recoveryFolder, newest;
        private static readonly object Publication = new();

        private static string ReportFolder(LlmTacticsSettings settings)
        {
#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
            if (Environment.GetEnvironmentVariable("DEMONS_FILM_QA") == "1")
                return DuelFilmCheck.Output == null ? null : Path.Combine(DuelFilmCheck.Output, "MoveReports");
#endif
#if UNITY_EDITOR_WIN
            return settings?.LocalTrial?.Reports;
#else
            return Path.Combine(Application.persistentDataPath, "MoveReports");
#endif
        }

#if UNITY_EDITOR_WIN
        internal static void ResetEditorReports()
        {
            Application.quitting -= OnClosing;
            lock (Publication) recoveryFolder = newest = null;
        }
#endif

        // The duel's normal quit handler waits asynchronously. This bounded
        // final drain also covers returning to the menu and quitting there.
        private static void OnClosing()
        {
            Task drain;
            lock (SaveLock) drain = writes;
            if (!drain.IsCompleted) drain.Wait(550);
            DuelLocalInference.End();
        }

        internal static void PrepareRecovery(LlmTacticsSettings settings)
        {
#if UNITY_EDITOR_WIN
            if (DuelEditorInference.Trial != null) return;
#endif
            string directory = ReportFolder(settings);
            if (directory == null || directory == recoveryFolder) return;
            recoveryFolder = directory;
            Application.quitting -= OnClosing;
            Application.quitting += OnClosing;
            try
            {
                if (!Directory.Exists(directory)) return;
                var pending = new List<string>();
                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    string id = Path.GetFileNameWithoutExtension(path);
                    if (id.Length != 26 || id[8] != '-' || id[15] != '-' || id[19] != '-') continue;
                    string extension = Path.GetExtension(path);
                    if (extension == PendingExtension) pending.Add(path);
                    else if (extension == ".json" && string.CompareOrdinal(id, newest) > 0) newest = id;
                }
                pending.Sort(StringComparer.Ordinal);
                foreach (var path in pending)
                {
                    try
                    {
                        if (new FileInfo(path).Length > 16 * 1024 * 1024) continue;
                        var prior = JsonUtility.FromJson<DuelMoveReport>(File.ReadAllText(path, Encoding.UTF8));
                        if (prior != null && prior.reportId == Path.GetFileNameWithoutExtension(path) &&
                            prior.RestoreTickets(settings)) prior.Schedule(directory);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("Unreadable pending move report. " + e.GetType().Name);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("Move recovery folder unavailable. " + e.GetType().Name);
            }
        }

        private bool RestoreTickets(LlmTacticsSettings settings)
        {
            // Only the current bundle's local endpoint is eligible. Files can
            // contain facts and choices, never a server, filename or command.
            if (model != settings.model || settings.LocalMovePort <= 0 || portrait == null ||
                moves == null || moves.Count > 4096 || !Safe(instruction) ||
                !Safe(portrait.instruction) || !Safe(portrait.observation) || !Menu(portrait.statements)) return false;
            for (int i = 0; i < moves.Count; ++i)
            {
                Row r = moves[i];
                if (r == null || r.id != i + 1 || !Safe(r.observation) || r.options == null ||
                    !Menu(Array.ConvertAll(r.options, opt => opt?.reply))) return false;
                if (r.answer?.complete != true && (r.usedAt > 0 || r.appliedAt > 0)) return false;
            }
            closed = true;
            foreach (var r in moves)
            {
                if (r.answer?.complete == true && !string.IsNullOrEmpty(r.selection?.reply)) continue;
                r.recovered = true;
                r.answer = null;
                r.selection = null;
                r.Ticket = DuelLocalInference.Send(settings, instruction, r.observation,
                    Array.ConvertAll(r.options, opt => opt.reply), true);
            }
            if (portrait.answer?.complete != true || string.IsNullOrEmpty(portrait.selected))
            {
                portrait.recovered = true;
                portrait.selected = null;
                portrait.answer = null;
                portrait.Ticket = DuelLocalInference.Send(settings, portrait.instruction, portrait.observation,
                    portrait.statements, true);
            }
            return true;

            static bool Safe(string text) => !string.IsNullOrEmpty(text) && text.Length < 1536 &&
                text.IndexOfAny(new[] { '\n', '\r', '\t', '\0', '<', '>' }) < 0;
            static bool Menu(string[] items) => items != null && items.Length >= 2 && items.Length <= 24 &&
                Array.TrueForAll(items, text => Safe(text) && text.Length <= 80 && !text.Contains("\""));
        }

        private void Schedule(string directory)
        {
            if (directory == null) return;
            lock (SaveLock)
            {
                // One round waiting for a reply must not delay the next
                // round's checkpoint. Only the shared HTML needs ordering.
                var task = Task.Run(() => Write(directory, reportId));
                writes = writes.IsCompleted ? task : Task.WhenAll(writes, task);
            }
        }

        private static void Atomic(string path, string text, bool bom = false)
        {
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(bom));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        private void Checkpoint(string file) => Atomic(file + PendingExtension, DuelLocalInference.SerializeReport(this));

        private void Publish(string directory, string file)
        {
            Atomic(file + ".json", DuelLocalInference.SerializeReport(this));
            Atomic(file + ".md", Explain(), true);
            lock (Publication)
            {
                if (string.CompareOrdinal(reportId, newest) >= 0)
                {
                    Atomic(Path.Combine(directory, "最近一局.html"), Html(reportId));
                    newest = reportId;
                }
            }
            if (valid == moves.Count && !string.IsNullOrEmpty(portrait.selected))
                File.Delete(file + PendingExtension);
            else Checkpoint(file);
        }
    }
}
