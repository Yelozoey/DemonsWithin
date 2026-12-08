using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace DemonsWithin
{
    internal enum CommentaryCue { Observe, Pressure, Retreat, Guard, Dodge }

    internal sealed class DuelTacticsPolicy
    {
        [Serializable]
        private sealed class Configuration
        {
            public int schema;
            public float retreatSeconds = .4f;
            public float retreatPeakMetres = 2.55f;
            public float retreatEndMetres = 2f;
            public float strafeSeconds = .8f;
            public float strafeEndMetres = 2.8f;
            public float pressureEndMetres = 2f;
            public float stationarySeconds = 1f;
            public string planningHint;
            public string thinkingLabel;
            public int commentarySchema;
            public string commentaryMode;
            public CommentaryLines commentaryLines;
        }

        [Serializable]
        private sealed class CommentaryLines
        {
            public string[] observe, pressure, retreat, guard, dodge;

            internal string[] For(CommentaryCue cue) => cue switch
            {
                CommentaryCue.Pressure => pressure,
                CommentaryCue.Retreat => retreat,
                CommentaryCue.Guard => guard,
                CommentaryCue.Dodge => dodge,
                _ => observe
            };

            internal bool IsValid =>
                Valid(observe) && Valid(pressure) && Valid(retreat) && Valid(guard) && Valid(dodge);

            private static bool Valid(string[] lines) =>
                lines is { Length: >= 2 and <= 8 } &&
                lines.All(line => !string.IsNullOrWhiteSpace(line) && line.Length <= 20 &&
                    !line.Contains('\r') && !line.Contains('\n')) &&
                lines.Select(line => line.Trim()).Distinct(StringComparer.Ordinal).Count() == lines.Length;
        }

        private static readonly CommentaryLines BuiltinCommentaryLines = new()
        {
            observe = new[]
            {
                "对照最近的起手和应对。",
                "按当前距离筛选可用招式。",
                "继续观察，确认反应是否重复。",
                "比较这次和先前的交手。",
                "查看距离和时机是否一致。",
                "证据较少，先考虑低风险试探。"
            },
            pressure = new[]
            {
                "连续起手，检查收招空档。",
                "进攻节奏较快，优先检查防御。",
                "对照起手频率和反打窗口。",
                "先看下一次进攻能否被打断。",
                "检查能否避开当前攻势。",
                "观察连招之间有没有空隙。"
            },
            retreat = new[]
            {
                "距离在拉开，检查追击范围。",
                "记录后撤，比较追击和试探。",
                "核对后撤速度和可用位移。",
                "确认目标是否还在出招范围。",
                "看看能否在合适距离截住后撤。",
                "确认后撤方向再选接近方式。"
            },
            guard = new[]
            {
                "观察到格挡，检查压制选项。",
                "比较延迟出手和连续施压。",
                "确认你是否继续保持格挡。",
                "检查当前距离能否压制格挡。",
                "记录防守反应，核对出招窗口。",
                "对照格挡时机和可用招式。"
            },
            dodge = new[]
            {
                "观察到闪避，核对走位和落点。",
                "检查闪避后的收招窗口。",
                "确认移动方向再选跟进方式。",
                "比较跟随走位和原地反打。",
                "检查能否赶上闪避后的站位。",
                "观察闪避方向是否重复。"
            }
        };

        internal readonly struct Observation
        {
            internal readonly float Distance, RetreatSeconds, RetreatSpeed, StrafeSeconds, StationarySeconds;
            internal readonly int Attacks, Dodges, IncomingWinds;

            internal Observation(float distance, float retreatSeconds, float retreatSpeed, float strafeSeconds,
                float stationarySeconds, int attacks, int dodges, int incomingWinds)
            {
                Distance = distance;
                RetreatSeconds = retreatSeconds;
                RetreatSpeed = retreatSpeed;
                StrafeSeconds = strafeSeconds;
                StationarySeconds = stationarySeconds;
                Attacks = attacks;
                Dodges = dodges;
                IncomingWinds = incomingWinds;
            }
        }

        private const int InstructionBudget = 4096;
        private readonly Configuration tuning;
        private readonly Script script;
        private readonly DynValue rankGoal;
        private bool rankingFailed;

        internal static DuelTacticsPolicy Default { get; } = new(new Configuration(), null, null);
        internal float StationarySeconds => tuning.stationarySeconds;
        internal float PressureEndMetres => tuning.pressureEndMetres;
        internal string ThinkingLabel => tuning.thinkingLabel;
        internal string PlanningHint => tuning.planningHint;
        internal bool HasLuaRanking => rankGoal != null && !rankingFailed;

        internal IReadOnlyList<string> Commentary(CommentaryCue cue) =>
            (tuning.commentaryMode == "analysis" ? tuning.commentaryLines : BuiltinCommentaryLines).For(cue);

        private DuelTacticsPolicy(Configuration tuning, Script script, DynValue rankGoal)
        {
            this.tuning = tuning;
            this.script = script;
            this.rankGoal = rankGoal;
        }

        internal bool SustainedRetreat(float seconds, float peakMetres, float endMetres) =>
            seconds >= tuning.retreatSeconds &&
            (peakMetres >= tuning.retreatPeakMetres || endMetres >= tuning.retreatEndMetres);

        internal bool SustainedStrafe(float seconds, float endMetres) =>
            seconds >= tuning.strafeSeconds && endMetres <= tuning.strafeEndMetres;

        internal static DuelTacticsPolicy Load(string json, string lua)
        {
            var tuning = new Configuration();
            if (json != null)
            {
                JsonUtility.FromJsonOverwrite(json, tuning);
                if (tuning.schema != 1 ||
                    !Within(tuning.retreatSeconds, .15f, 3f) ||
                    !Within(tuning.retreatPeakMetres, .5f, 8f) ||
                    !Within(tuning.retreatEndMetres, .5f, tuning.retreatPeakMetres) ||
                    !Within(tuning.strafeSeconds, .15f, 3f) ||
                    !Within(tuning.strafeEndMetres, .5f, 8f) ||
                    !Within(tuning.pressureEndMetres, .5f, 4f) ||
                    !Within(tuning.stationarySeconds, .15f, 3f) ||
                    (tuning.planningHint?.Length ?? 0) > 240 || (tuning.thinkingLabel?.Length ?? 0) > 64)
                    throw new InvalidDataException("Invalid duel tactics configuration.");
                if (tuning.commentarySchema != 0 && (tuning.commentarySchema != 1 || tuning.commentaryLines?.IsValid != true))
                    throw new InvalidDataException("Invalid demon commentary configuration.");
                if (!string.IsNullOrEmpty(tuning.commentaryMode) &&
                    (tuning.commentaryMode != "analysis" || tuning.commentarySchema != 1))
                    throw new InvalidDataException("Invalid demon commentary mode.");
            }

            if (lua == null)
                return new DuelTacticsPolicy(tuning, null, null);

            // Only Lua instructions and scalar observation data are exposed to remote scripts.
            var script = new Script(CoreModules.None);
            var rankGoal = Run(script, script.LoadString(lua, codeFriendlyName: "Duel tactics"));
            if (rankGoal.Type != DataType.Function)
                throw new InvalidDataException("Duel tactics Lua must return a ranking function.");

            var policy = new DuelTacticsPolicy(tuning, script, rankGoal);
            policy.Score("probe", default);
            return policy;
        }

        internal T[] Order<T>(List<T> offers, Func<T, string> goal, Observation observation)
        {
            if (!HasLuaRanking || offers.Count < 2)
                return offers.ToArray();
            try
            {
                // OrderByDescending is stable when scripts give two candidates equal priority.
                return offers.Select(offer => (offer, score: Score(goal(offer), observation)))
                    .OrderByDescending(candidate => candidate.score).Select(candidate => candidate.offer).ToArray();
            }
            catch (Exception error) when (error is InterpreterException or InvalidDataException)
            {
                rankingFailed = true;
                Debug.LogWarning($"Duel tactics Lua ranking disabled for this launch: {error.Message}");
                return offers.ToArray();
            }
        }

        private double Score(string goal, Observation read)
        {
            var context = new Table(script);
            context.Set("distance", DynValue.NewNumber(read.Distance));
            context.Set("retreat_seconds", DynValue.NewNumber(read.RetreatSeconds));
            context.Set("retreat_speed", DynValue.NewNumber(read.RetreatSpeed));
            context.Set("strafe_seconds", DynValue.NewNumber(read.StrafeSeconds));
            context.Set("stationary_seconds", DynValue.NewNumber(read.StationarySeconds));
            context.Set("attacks", DynValue.NewNumber(read.Attacks));
            context.Set("dodges", DynValue.NewNumber(read.Dodges));
            context.Set("incoming_winds", DynValue.NewNumber(read.IncomingWinds));
            DynValue result = Run(script, rankGoal, DynValue.NewString(goal), DynValue.NewTable(context));
            if (result.Type != DataType.Number || !(result.Number >= -100 && result.Number <= 100))
                throw new InvalidDataException("Duel tactics Lua must return a score from -100 to 100.");
            return result.Number;
        }

        private static DynValue Run(Script script, DynValue function, params DynValue[] arguments)
        {
            var coroutine = script.CreateCoroutine(function).Coroutine;
            coroutine.AutoYieldCounter = InstructionBudget;
            DynValue result = coroutine.Resume(arguments);
            if (coroutine.State != CoroutineState.Dead)
                throw new InvalidDataException("Duel tactics Lua exceeded its instruction budget.");
            return result;
        }

        private static bool Within(float value, float lower, float upper) => value >= lower && value <= upper;
    }
}
