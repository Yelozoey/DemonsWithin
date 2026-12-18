"""Counter decisions need a factual prefix, an observed attack and a recorded execution."""
from pathlib import Path
import random
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from corpus import AFTER_STEP, BLOCK, COPY, DODGE, LOW, SWITCH, label
from duel_string_review import check_return
from duel_switch_review import fact,statement,verify_switches
from return_data import contrast, pairs, replay, with_rate
from switch_score import counter, score, verify_response


def entry(chances=4, linked=3, streak=2):
    text=(f"地面命中可接{chances}次，实接{linked}次。"+fact(3,2)+
          f"当前流式已连续起手{streak}次。拳势起手重复2次。")
    choices=[SWITCH,COPY]
    topic,goal=label(text,choices)
    return dict(id=1,kind="switch_replay",source="match",move=1,instruction="题",
                facts=text,choices=choices,target=goal,focus=topic)


class ConditionalTraining(unittest.TestCase):
    def test_threshold_and_legal_replies(self):
        self.assertEqual(replay(entry(2,2)),entry(2,2))
        for n in range(3,17):
            for k in range(n+1):
                row=replay(entry(n,k),True)
                self.assertEqual(row["choices"],[SWITCH,AFTER_STEP,COPY])
                self.assertEqual(row["target"], AFTER_STEP if k*3>=2*n else SWITCH)
                self.assertEqual("至少占" in row["facts"],k*3>=2*n)
        early=replay(entry(streak=1),True)
        self.assertEqual(early["target"],COPY)
        self.assertEqual(label(early["facts"]+LOW,[*early["choices"],DODGE,BLOCK])[1],BLOCK)

    def test_priorities_and_invalid_counts(self):
        for invalid in ("地面命中可接2次，实接2次。","地面命中可接3次，实接4次。","无",
                        with_rate(entry()["facts"]),entry()["facts"]*2):
            with self.assertRaises(ValueError):
                with_rate(invalid)
        row=replay(entry(),True)
        self.assertEqual(label(row["facts"]+LOW,[*row["choices"],DODGE,BLOCK])[1],BLOCK)
        self.assertEqual(contrast(replay(entry(streak=1),True),random.Random(3)),[])

    def test_control_boundary_and_one_change(self):
        a,b=contrast(replay(entry(),True),random.Random(3))
        self.assertEqual(list(pairs([b,a])),[[a,b]])
        for x in (dict(b,facts=b["facts"].replace("至少占","不到")),dict(b,facts=b["facts"]+"多余"),
                  dict(b,choices=b["choices"][::-1]),dict(b,control=0),dict(b,target=SWITCH),
                  dict(b,facts=b["facts"].replace("续招至少占三分之二。",""))):
            with self.assertRaises(ValueError):
                list(pairs([x,a]))
        with self.assertRaises(ValueError):
            list(pairs([b]))
        annotated=[dict(r,before=10.,after=12.,base=SWITCH,candidate=r["target"])for r in (a,b)]
        result=score(annotated,True)
        self.assertEqual(result["base"]["correct_groups"],0)
        self.assertEqual(result["candidate"]["correct_groups"],1)
        self.assertEqual(result["candidate"]["forecast"]["chosen"],2)
        self.assertEqual(result["candidate"]["return"]["counter"],1)

    def test_menu_evidence(self):
        facts=replay(entry(),True)["facts"]
        options=[dict(reply=x,evidence=statement(3,2),tactic="bait_step",
                      follow="punish_recovery" if x==AFTER_STEP else "") for x in (SWITCH,AFTER_STEP)]
        row=dict(id=1,step=8,observation=facts,options=options,selection=options[1],usedAt=10,baitCounterAt=0)
        p=dict(switchExamples=3,switchPeriod=2,observation=fact(3,2),statements=[statement(3,2)])
        starts=[(i+1,i//2)for i in range(8)]
        self.assertFalse(verify_switches(p,[row],starts))
        for x in (dict(row,observation=facts.replace("至少占","不到")),dict(row,options=[options[0]]),
                  dict(row,options=[options[0],dict(options[1],follow="")])):
            self.assertTrue(verify_switches(p,[x],starts))



def instance():
    owner=dict(id=1,selection=dict(reply=AFTER_STEP,follow="punish_recovery"),
               used="bait_step",usedAt=60,baitSteps=12,baitMetres=.73,
               baitReplyStep=63,baitReplySegment=3,baitReplyLast="Guarded",baitReplyLoss=2,
               baitReplyContacts=1,baitCounterAt=84,baitCounterVersion=8)
    event=dict(kind="style_return",tactic="punish_recovery",requestId=1,step=84,evidence=[60,63,8])
    attack=dict(originPlan=1,attack=True,segment=1,asset="fist",step=84,damage=12,strike="Hit")
    signal=dict(actionAsset="fist",planId=1,step=84,branchState="")
    data=dict(fixedStepSeconds=.02,llm=[event],opponentBehaviors=[signal],
              playerStarts=[dict(form="Fist",segment=3,step=63,clip="combo")],
              strikes=[dict(attacker="Player",step=78,lost=2,clip="combo",result="Guarded")])
    rows=[owner,dict(player=True,attack=True,step=63,actorVersion=8,segment=3,asset="combo",damage=2),attack]
    closed=dict(evidence=[60,63],reason="Guarded",step=78)
    return owner,rows,data,closed


class PhysicalCounter(unittest.TestCase):
    def test_segment_is_not_another_opener(self):
        o,rows,d,e=instance()
        verify_response("test",o,rows,d,e,None)
        d["playerStarts"].insert(0,dict(form="Fist",step=62,segment=2))
        with self.assertRaises(ValueError):
            verify_response("test",o,rows,d,e,None)
        with self.assertRaises(ValueError):
            verify_response("test",dict(o,baitReplyStep=0),rows,d,
                            dict(e,evidence=[60,0],reason="no_response"),None)

    def test_not_credited_twice(self):
        o,rows,d,e=instance()
        self.assertEqual(counter("x",o,rows,d,[e]),rows[-1])
        self.assertEqual(counter("x",dict(o,baitCounterAt=0,baitCounterVersion=0),
                                 rows[:-1],dict(d,llm=[]),[e]),{})
        for changed in (dict(baitCounterAt=0),dict(baitCounterVersion=9),dict(baitReplyStep=60),
                        dict(baitReplyLast="Hit"),dict(baitSteps=0),dict(baitCounterAt=71),
                        dict(selection=dict(reply=SWITCH)),dict(baitCounterReason="new_swing")):
            with self.assertRaises(ValueError):
                counter("x",dict(o,**changed),rows,d,[e])
        for bad in (dict(d,llm=d["llm"]*2),dict(d,opponentBehaviors=[]),
                    dict(d,playerStarts=d["playerStarts"]+[dict(step=80)])):
            with self.assertRaises(ValueError):
                counter("x",o,rows,bad,[e])
        for bad in (dict(e,step=90),dict(e,reason="Hit"),dict(e,reason="no_response")):
            with self.assertRaises(ValueError):
                counter("x",o,rows,d,[bad])

    def test_later_segment_is_independently_recognized(self):
        o,rows,d,e=instance()
        o.update(baitWatchStep=80,baitWatchSegment=4,baitWatchVersion=9,baitCounterVersion=9,baitWatchResult="Miss",
                 baitCounterAt=107)
        d["llm"][0].update(evidence=[60,80,9],step=107)
        d["llm"].append(dict(kind="style_wait_link",requestId=1,evidence=[63,9,4],step=80))
        d["opponentBehaviors"][0]["step"]=107
        d["strikes"].append(dict(attacker="Player",clip="kick",step=101,lost=0,result="Miss"))
        d["playerStarts"].append(dict(form="Fist",clip="kick",segment=4,step=80))
        rows[-1]["step"]=107
        rows.insert(2,dict(player=True,attack=True,step=80,actorVersion=9,segment=4,asset="kick",damage=0))
        self.assertEqual(counter("x",o,rows,d,[e]),rows[-1])
        for changed in (dict(llm=d["llm"][:1]),dict(strikes=d["strikes"][:1]),
                        dict(playerStarts=d["playerStarts"][:1]+[dict(d["playerStarts"][1],segment=1)])):
            with self.assertRaises(ValueError):
                counter("x",o,rows,dict(d,**changed),[e])
        d["strikes"][0]["result"]="Hit"
        with self.assertRaises(ValueError):
            counter("x",o,rows,d,[e])
        with self.assertRaises(ValueError):
            verify_response("x",o,rows,d,e,None)

    def test_simultaneous_or_delayed_input_does_not_earn_a_return(self):
        row=dict(returnStart=40,retreatAt=1,replyAt=9,replySegment=1,arm="read",lead=8,
                 returnReason="",response="Miss",returnVerdict="Hit",returnDamage=12,dealt=39)
        check_return(row)
        for other in (dict(arm="straight"),dict(replyAt=1),dict(lead=0),dict(lead=48),
                      dict(replyAt=46),dict(returnDamage=40),dict(response="Hit")):
            with self.assertRaises(ValueError):
                check_return(dict(row,**other))
