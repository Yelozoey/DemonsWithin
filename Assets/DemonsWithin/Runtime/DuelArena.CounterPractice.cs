using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private enum Practice { Dummy, Counter, Retreat, ReadReply }
        private readonly DuelMissReplies practiceReplies = new();
        private DuelMissReplies.Pattern expectedReply;
        private Practice practice;
        private bool PracticeActive => comboTraining && practice != Practice.Dummy && !lucyDemo;
        private readonly System.Random practiceRandom = new();
        private bool practiceDouble, practiceOpening;
        private int practiceStart;
        private string practiceResult;
        private GUIStyle practiceText;

        private void CyclePractice()
        {
            practice = practice switch
            {
                Practice.Dummy => Practice.Counter,
                Practice.Counter => Practice.Retreat,
                Practice.Retreat => Practice.ReadReply,
                _ => Practice.Dummy
            };
            practiceReplies.Clear();
            ResetDuel();
        }

        private void PreparePractice()
        {
            practiceOpening = false;
            practiceResult = null;
            if (!PracticeActive) return;
            practiceStart = Mathf.CeilToInt(1.2f / Time.fixedDeltaTime) + 1;
            practiceReplies.CancelWindow();
            expectedReply = practiceReplies.Read;
            practiceDouble = practice == Practice.ReadReply ? expectedReply == DuelMissReplies.Pattern.Rush :
                practice == Practice.Retreat && practiceRandom.Next(2) == 1;
            if (practice == Practice.Counter)
                demon.AddPosturePressure(demon.CurrentMaxPosture - 1f);
            rig.SetLocked(true);
        }

        private void StepPractice(float delta)
        {
            int t = combatStep - practiceStart;
            if (t == 0 && practice == Practice.ReadReply && practiceDouble) practiceReplies.SpendRead();
            bool counter = practice == Practice.Counter;
            var intent = new OpponentIntent(DuelTacticMove.Guard);
            if (practiceResult == null && (t == 0 || t == 4 && practiceDouble))
                intent = counter ? new OpponentIntent(DuelTacticMove.Thrust, action: DuelAction.Thrust)
                    : new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0);
            StepBot(demon, player, intent, delta);
            if (practiceResult != null) return;

            var left = player.AssessStrike(demon);
            var right = demon.AssessStrike(player);
            if (practice == Practice.ReadReply)
            {
                practiceReplies.Tick(combatStep, player.ActionVersion, player.Move?.Attack == true,
                    right == StrikeResult.Hit, delta);
                if (right == StrikeResult.Miss && !practiceOpening && player.CanAct)
                    practiceReplies.Begin(combatStep, player.ActionVersion);
            }
            bool replying = player.Move != null;
            var attack = demon.Move;
            int index = demon.LastResolvedStrikeIndex;
            if (left != StrikeResult.None) ApplyStrike(player, demon, left, player.Move, player.LastResolvedStrikeIndex);
            if (right != StrikeResult.None) ApplyStrike(demon, player, right, attack, index);

            if (right == StrikeResult.Hit)
                practiceResult = counter ? "突刺命中你了，看到起手按 X" :
                    !practiceOpening ? "第一拳命中，试着更早后撤" :
                    replying || left != StrikeResult.None ? "还击太早，被第二拳打断" : "被第二拳打中，注意距离";
            else if (left != StrikeResult.None)
                practiceResult = !practiceOpening ? "出拳太早，先让对手出手" : left switch
                {
                    StrikeResult.Hit => counter ? "识破成功，追击命中" : "骗空成功，反击命中",
                    StrikeResult.Guarded => "对手已经恢复防守，试着早点出手",
                    StrikeResult.Miss => "反击落空，注意两人的间距",
                    _ => "对手化解了反击"
                };
            else if (!practiceOpening && right != StrikeResult.None)
            {
                practiceOpening = counter ? right == StrikeResult.Mikiri : right == StrikeResult.Miss;
                if (!practiceOpening) practiceResult = counter ? "试试用 X 正面识破突刺" : "先向后跑，让第一拳落空";
            }
            if (practiceResult == null && t * delta >= 2.8f)
                practiceResult = practiceOpening ? "错过追击，试试按左键" : "未完成本次练习";
        }

        private void DrawPractice(Rect area)
        {
            practiceText ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            bool counter = practice == Practice.Counter;
            string prompt = counter ? "识破追击   ·   看到突刺按 X，破防后按左键" : "后撤骗拳   ·   后跑躲拳，留意第二拳，再按左键";
            if (practice == Practice.ReadReply)
                prompt = "反击习惯   ·   连续两次抢攻，再试着等一拍";
            if (practiceResult != null)
            {
                string reason = practice != Practice.ReadReply ? "" : expectedReply switch
                {
                    DuelMissReplies.Pattern.Rush => "猜你抢攻，",
                    DuelMissReplies.Pattern.Wait => "猜你会等，",
                    _ => "试探，"
                };
                prompt = reason + (counter ? "" : practiceDouble ? "双拳   ·   " : "单拳   ·   ") + practiceResult;
            }
            else if (combatStep < practiceStart)
                prompt = $"准备  {Mathf.CeilToInt((practiceStart - combatStep) * Time.fixedDeltaTime)}   ·   " + prompt;
            GUI.Label(area, prompt + "     R 重试   F2 切换", practiceText);
        }
    }
}
