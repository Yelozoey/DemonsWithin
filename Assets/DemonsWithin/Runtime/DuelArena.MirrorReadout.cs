using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // Text comes from committed combat events. Nothing on this path writes a command or
        // changes the opponent's plan. Keep the copy of a previous guard distinct from a read.
        private int guardCopyAt, guardExample, guardConfirmed;
        private void NoteCopiedGuard(FighterPhase before)
        {
            if (before == FighterPhase.Guard || demon.Phase != FighterPhase.Guard ||
                opponent.DefenseSource != "mirror_guard" || opponent.DefenseEvidence <= 0 ||
                opponent.DefenseConfirmed >= combatStep) return;
            guardCopyAt = combatStep;
            guardExample = opponent.DefenseEvidence;
            guardConfirmed = opponent.DefenseConfirmed;
        }

        private string MoveSummary(DuelActionAsset asset)
        {
            if (asset != null && asset.Space == ActionSpace.Ground)
                foreach (var style in player.Loadout.Styles)
                    if (style?.Ground == asset) return LocalStyle(style.Name);
            return asset == null ? "起手" :
            asset.Space == ActionSpace.GroundLaunch ? "挑空" : asset.Action == DuelAction.AirDive ? "下砸" :
            asset.Space == ActionSpace.Air ? "空中追击" : asset.IsThrust ? "直刺" :
            asset.Action == DuelAction.Delayed ? "延迟出招" :
            asset.Action == DuelAction.BlinkStrike ? "瞬身" : "地面连招";
        }

        private void ExplainExchange(ref string seen, ref string evidence, ref string choice, ref string reason,
            ref string action, ref string effect)
        {
            var bot = opponent;
            var mirror = bot.Mirror;
            var air = mirror?.Air;
            var rhythm = mirror?.Cadence;
            var lesson = bot.Imitation.Favorite;
            bool committed = rhythm?.Showing == true;
            bool beat = rhythm != null && (rhythm.OnBeat || rhythm.ReturnLesson);
            bool hurt = demon.Phase is FighterPhase.Stagger or FighterPhase.Broken;
            var asset = lesson.Asset;
            bool knows = bot.Imitating && asset != null && lesson.Matches >= 2;
            bool copyGuard = guardCopyAt > 0 && combatStep-guardCopyAt <= 45 &&
                guardCopyAt > (rhythm?.Recent?.committed ?? 0) && !hurt && demon.Move == null &&
                demon.Phase is FighterPhase.Guard or FighterPhase.Ready;

            if (!committed && !beat)
            {
                if (knows)
                {
                    seen = $"{MoveSummary(asset)}  ·  {lesson.Matches} 次";
                    bool dive = false;
                    int count = asset.Space == ActionSpace.GroundLaunch && air != null ? air.Known(asset,out dive) : 0;
                    if (count > 0)
                        evidence = count == 1 ? "上次挑空后，你没再追击。" :
                            dive ? $"上次连了 {count} 段，用下砸收尾。" : $"上次从挑空接到第 {count} 段。";
                    else if (lesson.Distance > 0f)
                        evidence = $"最近一次出手相距 {lesson.Distance:F1} 米。";
                }
                else if (recap.Openers == 0 && mirror != null)
                {
                    seen = player.Phase == FighterPhase.Guard ? "你架起了防御" :
                        !player.WantsMovement ? "你还没出手" : "你的步法  ·  "+PlayerMovementLabel(
                            Vector3.ProjectOnPlane(player.transform.position-demon.transform.position,Vector3.up));
                    evidence = "先看你的步法和起手。";
                }
                else if (player.CarryingAirTarget && recap.LaunchHits > 0)
                {
                    seen = player.Move?.Action == DuelAction.AirDive ? "你从空中下砸" :
                        recap.Chain > 1 && recap.PlayerHit ? $"你的空连  ·  第 {recap.Chain} 击" : "你已挑空心魔";
                    evidence = "留意你的追击和收尾。";
                }
                else if (recap.Openers == 1 && player.Move?.Space == ActionSpace.GroundLaunch &&
                    (bot.Perception.Recognized || recap.LaunchHits > 0))
                {
                    seen = "第一次挑空";
                    evidence = recap.LaunchHits > 0 ? "留意你会怎样接下一招。" : "记下第一次出手的距离。";
                }
                else if (bot.Imitating && recap.Openers > 0 && player.Phase == FighterPhase.Ready)
                    evidence = $"已见过你 {recap.Openers} 次起手。";
            }

            if (!committed && demon.Move != null && bot.LastLesson.Asset == demon.Move)
            {
                var source = bot.LastLesson;
                choice = source.FromRound > 0 ? $"记忆  ·  第 {source.FromRound} 局" :
                    bot.LastChoice.Tactic == OpponentTactic.LlmPlan ? "模型  ·  模仿起手" : "模仿你的起手";
                reason = source.FromRound > 0 ? "沿用那一局的起手习惯。" :
                    $"第 {source.Number} 次起手  ·  {MoveSummary(source.Asset)}";
            }

            if (copyGuard)
            {
                int ms = Mathf.RoundToInt((guardConfirmed-guardExample+1)*Time.fixedDeltaTime*1000);
                seen = "你刚才架起了防御";
                evidence = $"连续观察 {ms} 毫秒后记下姿势。";
                choice = "模仿防守";
                reason = "跟着你刚才的动作架起防御。";
            }
            else if (committed && rhythm.Recent is { } wager)
            {
                if (wager.pose == 0)
                {
                    seen = $"连续 {wager.examples} 次{MoveSummary(wager.anticipated)}";
                    float interval = .5f * (wager.third-wager.first) * Time.fixedDeltaTime;
                    evidence = $"平均每 {interval:F1} 秒出一次手。";
                }
                if (wager.answer <= 0 && wager.outcome == "covered")
                    reason = wager.choice == "step" ? "提前错步，躲过了这一击。" : "预判成功，挡下了这一击。";
                else if (wager.outcome == "no_contact")
                    reason = "你没按原来的节奏出手。";
                else if (wager.outcome == "changed")
                    reason = "这次出手变了，重新观察。";
            }
            else if (beat && rhythm.OnBeat && rhythm.Expected != null && !rhythm.ReturnLesson)
            {
                seen = $"连续 {rhythm.Streak} 次{MoveSummary(rhythm.Expected)}";
                if (bot.Tactics.CanUseStyle && bot.Tactics.StrategyBranches is { Length: > 0 } names &&
                    names[0] == LlmTacticsPlanner.GuardEcho)
                {
                    choice = "模型  ·  准备回敬";
                    reason = "先押节奏，挡住再模仿。";
                }
            }

            if (hurt)
            {
                if (!committed && !beat && bot.Tactics.PauseReason != null)
                {
                    choice = "暂缓出招";
                    reason = "恢复后再看能否接着出手。";
                }
                action = demon.IsPostureBroken ? "架势已破" : demon.IsAirborne ? "浮空受击" : "受击硬直";
                effect = demon.IsPostureBroken ? "架势恢复前无法防御。" :
                    demon.IsAirborne ? "落地前无法出招。" : "受击中，暂时无法还手。";
            }
            else if (demon.Phase == FighterPhase.Landing)
            {
                action = "落地收势";
                effect = "先站稳，再决定下一招。";
            }
            else if (demon.Phase == FighterPhase.Guard)
            {
                action = "架防";
                effect = recap.PlayerHit && recap.Resolution == StrikeResult.Guarded && combatStep-recap.StrikeStep < 35
                    ? $"挡下你的{MoveSummary(recap.Last)}。" : "守住正面，等待接触。";
            }
            else if (demon.Phase == FighterPhase.Dodge)
            {
                if (demon.IsSliding) effect = "借滑步缩短距离。";
                else if (demon.PerfectDodge)
                {
                    action = "完美闪避";
                    effect = "看你还在不在反击距离内。";
                }
                else if (recap.PlayerHit && recap.Resolution == StrikeResult.Dodged && combatStep-recap.StrikeStep < 35)
                    effect = $"避开了你的{MoveSummary(recap.Last)}。";
                else effect = "移出正面，调整站位。";
            }
            else if (demon.Move != null)
            {
                if (bot.LastChoice.PlanTactic == DuelOpponent.Invitation) action = "试探一拳";
                else if (bot.LastChoice.PlanTactic == DuelOpponent.Riposte) action = "闪避反击";
                else if (demon.Move.Space == ActionSpace.GroundLaunch)
                    action = (LocalStyle(demon.Style?.Name) ?? "空连") + "  ·  挑空";
                if (demon.Move.Action == DuelAction.AirDive) action = "下砸收尾";
                if (demon.Phase == FighterPhase.Windup)
                    effect = demon.ComboLength > 1 ? $"正在接第 {demon.ComboLength} 段。" : "已经起手，尚未命中。";
                else if (recap.Last == demon.Move && !recap.PlayerHit && combatStep - recap.StrikeStep < 60)
                    effect = recap.Resolution switch
                    {
                        StrikeResult.Hit => $"命中  ·  你受到 {recap.LastDamage} 点伤害",
                        StrikeResult.Guarded => "你挡住了这一招。",
                        StrikeResult.Dodged => "你避开了这一招。",
                        StrikeResult.Miss => "落空，正在收招。",
                        _ => effect
                    };
                else effect = DemonPhaseLabel();
            }
            else if (demon.IsAirborne)
            {
                action = demon.CarryingAirTarget ? "空中追击" : "空中";
                effect = demon.CarryingAirTarget ? "等待下一段衔接。" : "正在落地。";
            }
            else if (mirror?.Holding == true && demon.CanAct && bot.ActiveNode < 0)
            {
                action = demon.WantsMovement ? ActionLabel(bot.CurrentBehavior.move) : "对峙";
                effect = demon.WantsMovement ? "跟随你的移动节奏。" :
                    mirror.Engaged ? "等你的动作结束。" : mirror.Detail;
            }

            var phrase = bot.Imitation.GroundPair;
            if (!copyGuard && !committed && knows && phrase.Learned && phrase.From == asset &&
                demon.Move?.Space != ActionSpace.GroundLaunch)
            {
                string route = phrase.Route == DuelAction.Quick ? "顺接" : "变招";
                seen = $"{MoveSummary(phrase.From)}  ·  {route} {phrase.Examples} 次";
                evidence = $"上次隔了 {phrase.Gap * Time.fixedDeltaTime:F2} 秒接第二招。";
                if (bot.LastChoice.PlanTactic == LlmTacticsPlanner.PairEcho && bot.LastLesson.Asset == demon.Move &&
                    demon.Move != null)
                {
                    choice = bot.SamePairOpener ? "模型  ·  准备接招" : "模型  ·  模仿两招";
                    reason = "先看这次起手的结果。";
                }
            }
            var played = bot.PlayedPair;
            if (played.Learned && bot.PlayedPairAt > 0 && combatStep-bot.PlayedPairAt < 40 &&
                !hurt && bot.ContinuationExample == played.Second && demon.Move == played.To)
            {
                seen = $"{MoveSummary(played.From)}  ·  你的第二招";
                evidence = played.Route == DuelAction.Quick ? "你连续用了相同的接招。" : "你连续用了相同的变招。";
                choice = "模型  ·  两招回敬";
                reason = $"第二招也隔了 {played.Gap * Time.fixedDeltaTime:F2} 秒。";
            }
            if (air is { Repeating: true, Last: { } link } && demon.IsAirborne && !hurt &&
                link.start == air.LastCopy && combatStep - link.start < 34)
            {
                seen = link.exampleDive > 0 ? "你曾用下砸收尾" : $"你的空连  ·  第 {link.ordinal} 段";
                evidence = "这段来自你先前打出的连招。";
                choice = link.exampleDive > 0 ? "模仿下砸" : "模仿空中追击";
                reason = $"接续间隔 {(link.start-link.previous)*Time.fixedDeltaTime:F2} 秒。";
            }
        }
    }
}
