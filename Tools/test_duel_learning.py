"""Regression tests independent of a GPU, game copy, user history or model file."""
from pathlib import Path
from collections import Counter
import argparse
import json
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).parent / "DuelLearning"))
from corpus import BLOCK, DODGE, COUNTER, COPY, CAREFUL, STRIDE, LINK, LOW, HIGH, label, identity, portrait, digest
from crossover import unique_rows
from battle import copy_outcomes
from beat_motion import inspect, timeline
from worker import run
try:
    import numpy as np
except ImportError:
    np = None
else:
    from feedback import recent, HIT, FAILED, ONCE, TWICE
    from fit import backward, normalize, softmax, captured
    from gguf_weights import layout, export_lora, read_params
    from pair_loss import pairs, paired_gradient
    from select_profile import blend
    from pressure_check import expand
    from fit_pressure import ridge, direction, task_tokens
    from copy_check import expand as history_groups
    from interrupted import SINGLE, DOUBLE, histories, controls


class TestPairWaitMotion(unittest.TestCase):
    def test_repeated_render_frames_count_one_new_start_not_a_continuing_step(self):
        idle = "Lucy_Idle"
        walk = "Lucy_Walk_R_Start_Root"
        frames = [(8, "Ready", idle), (9, "Ready", walk), (9, "Ready", walk),
                  (10, "Ready", walk), (11, "Dodge", "Avoid")]
        def wait(i, at):
            return dict(id=i, segment=1, step=3, player=True, attack=True,
                        openingNumber=1, pairWaitFrom=at, pairWaitLast=at)
        moves = [wait(1, 9), wait(2, 10),
                 dict(player=True, attack=True, segment=2, step=12, openingNumber=2)]
        first, continuing = inspect("match", moves, frames)
        self.assertEqual((first["rendered"], first["newStarts"]), (2, 1))
        self.assertIsNone(first["second"])
        self.assertEqual((continuing["newStarts"], continuing["afterPhase"]), (0, "Dodge"))
        missing, = inspect("match", [wait(3, 18)], frames)
        self.assertIsNone(missing["newStarts"])

    def test_misaligned_track_rejected(self):
        frames = [dict(t="0.1", step="8", demonPhase="Ready")]
        with self.assertRaises(ValueError):
            timeline(frames, [dict(t="0.2", who="1", clip="Idle")])
        with self.assertRaises(ValueError):
            timeline(frames, [dict(t="0.1", who="0", clip="Idle")])


class TestDemonstrations(unittest.TestCase):
    def test_mentioning_one_hit_several_times_is_one_broken_copy(self):
        rows = [dict(used="echo_pair"),dict(segment=2),
                dict(id=3,segment=1,strike="Interrupted",originPlan=1,interruptedBy=2)]
        for key,t,tactic,amount in [(4,0,"",0),(5,59,"cover_string",0),(6,72,"punish_recovery",17),
                                    (7,97,"punish_recovery",0),(8,130,"echo_pair",12)]:
            rows.append(dict(id=key,usedAt=t,used=tactic,linkedDamage=amount,pairBreak=3))
        facts=copy_outcomes(rows)
        self.assertEqual(facts,dict(brokenPairs=1,citedPairs=1,mentions=5,rewardedCounters=0,reinforcedReads=0,
                                    firstCounter=1,firstRepeat=0,noFollowUp=0,
                                    counterOrders=2,counterHits=1,counterDamage=17,repeatedOrders=1))
        rows[-1]["pairBreak"]=2
        with self.assertRaisesRegex(ValueError,"Referenced"):
            copy_outcomes(rows)

    def test_label_keeps_pressure_above_earlier_patterns(self):
        self.assertEqual(label(LOW+"上次被骗。",[CAREFUL, DODGE, BLOCK])[1], BLOCK)
        self.assertEqual(label(HIGH,[BLOCK,DODGE])[1], DODGE)
        self.assertEqual(label("架势已耗过半，57%。闪避冷却已结束。"+LOW,[BLOCK,DODGE])[1],DODGE)
        self.assertEqual(label("闪避冷却还剩650毫秒。"+HIGH,[BLOCK,DODGE])[1],BLOCK)

    def test_unseen_content_has_no_invented_target(self):
        self.assertIsNone(label("我观察。",[COPY,COUNTER]))
        self.assertIsNone(label("上次被骗。",[COPY,COUNTER]))

    def test_same_options_different_observation(self):
        choices = [STRIDE, CAREFUL, COUNTER]
        raw = "对手习惯右移停顿再进攻。上次停360毫秒，打出2段。"
        self.assertEqual(label(raw,choices)[1],STRIDE)
        self.assertEqual(label("我刚模仿一次，最近一次没打中。"+raw,choices)[1],COUNTER)
        self.assertEqual(label("上次被骗。"+raw, choices)[1], CAREFUL)

    def test_split_rejects_same_input_different_order(self):
        row = dict(instruction="格斗", facts="近身", target="x", choices=["x","y"])
        self.assertEqual(identity(row),identity(dict(row,choices=["y","x"],target="y")))

    def test_holdout_cannot_reach_teacher_forcing(self):
        for key in ("test", "live", "pressure", "history"):
            with self.assertRaisesRegex(ValueError,"only training"):
                run(argparse.Namespace(dataset=Path(key+".jsonl"),capture=True))
        for option in ("shuffle", "adapter", "limit"):
            values = dict(dataset=Path("train.jsonl"),capture=True,shuffle=False,adapter=None,limit=None)
            values[option] = True
            with self.assertRaisesRegex(ValueError,"only training"):
                run(argparse.Namespace(**values))

    def test_both_live_arms_share_one_disjoint_crossover(self):
        def row(i,text):
            return dict(id=i,step=i,observation=text,options=[dict(reply=x) for x in (BLOCK,DODGE)],
                        selection=dict(reply=DODGE),answer=dict(text=DODGE))
        report = dict(instruction="Q",portrait={},moves=[row(1,HIGH),row(2,LOW),row(3,"unknown")])
        prior = {identity(dict(instruction="Q",facts=HIGH))}
        counts = Counter()
        data = list(unique_rows([("base",report),("new",report)],prior,counts))
        self.assertEqual(len(data),1)
        self.assertEqual(data[0]["target"],BLOCK)
        self.assertNotIn("answer",data[0])
        self.assertEqual(counts,dict(observed=1,duplicate=3,unscored=2,unscored_profile=2))

    def test_range_change_ahead_of_opening_stride(self):
        changed = "你前三次都在近身，最近4次都在2.4米外起手。"
        old = "你3次左移后出招，最近一次停了260毫秒再打出2招。"
        self.assertEqual(portrait(dict(openers=7,statements=[old,changed])),("portrait",changed))


@unittest.skipIf(np is None,"NumPy is required by the optional offline trainer")
class TestWeightUpdate(unittest.TestCase):
    def test_distinct_history_is_the_only_new_information(self):
        original = dict(id=9, kind="observed", focus="change", instruction="判断", choices=[LINK,COUNTER],
                        facts="相距170厘米。常接同样第二招。"+SINGLE+"答案：")
        groups = list(history_groups([original,dict(original,id=12)],set()))
        self.assertEqual(len(groups),1)
        group, = groups
        self.assertEqual([r["target"] for r in group],[COUNTER,COUNTER,LINK,LINK])
        self.assertEqual([r["replay"] for r in group],[True,False,False,False])
        for row, clue in zip(group,[SINGLE,DOUBLE,ONCE+HIT,""]):
            self.assertEqual(row["facts"],"相距170厘米。常接同样第二招。"+clue+"答案：")
            self.assertEqual(row["choices"],original["choices"])
        for row in group:
            self.assertEqual(list(history_groups([original],{identity(row)})),[])

    def test_different_menu_and_newer_threat_suppress_history(self):
        from random import Random
        text = "相距231厘米。常接同样第二招。"+DOUBLE
        row = dict(id=1,kind="observed",focus="change",choices=[LINK,COUNTER],facts=text+"答案：")
        self.assertEqual(list(histories(dict(row,choices=[LINK,COPY]))),[])
        for other in ("上次被骗。","对手习惯左移停顿再进攻。"):
            self.assertEqual(list(histories(dict(row,facts=other+row["facts"]))),[])
        pressure = dict(row,focus="escape",choices=[LINK,COUNTER,BLOCK,DODGE],
                        facts=text+"架势已耗过半，82%。闪避冷却已结束。"+HIGH+"答案：")
        self.assertEqual(list(history_groups([pressure],set())),[])
        cases=list(controls(pressure,Random(12)))
        self.assertTrue(cases)
        for item in cases:
            self.assertIn(item["target"],[BLOCK,DODGE])
            self.assertNotIn(DOUBLE+SINGLE,item["facts"])
            self.assertEqual(item["facts"].count("闪避冷却"),1)
            if "闪避冷却还剩" in item["facts"]:
                self.assertEqual(item["target"],BLOCK)

    def test_ridge_matches_primal_linear_regression(self):
        rng=np.random.default_rng(963)
        x,y=rng.normal(size=(5,13)),rng.normal(size=(5,3))
        weight=.012
        scale=weight*np.sum(x*x)/len(x)
        primal=np.linalg.solve(x.T@x+np.eye(x.shape[1])*scale,x.T@y)
        np.testing.assert_allclose(ridge(x,y,weight),primal.T,atol=1e-9)

    def test_pressure_update_preserves_other_logit_order(self):
        chosen=direction(np.array([.2,-.2,.7]),np.array([[1.,0.,0.],[0.,1.,0.]]))
        np.testing.assert_allclose(chosen,[0.,0.,1/.7],atol=1e-8)
        rows=[(dict(focus=k),ids) for k,ids in [
            ("cover",[1,2]),("cooldown",[1,2]),("escape",[2,1]),("escape",[6,3])]]
        self.assertEqual(task_tokens(rows),(2,1))
        with self.assertRaises(ValueError):
            task_tokens(rows[:2])

    def test_blind_controls_only_vary_own_state(self):
        sample=dict(kind="observed",choices=[BLOCK,DODGE,COUNTER],instruction="格斗",
                    facts="对手扫踢第2段。架势已耗过半，100%。闪避冷却已结束。"+HIGH+"答案：")
        group,=expand([sample,sample],set())
        self.assertEqual([x["target"] for x in group],[BLOCK,DODGE,BLOCK,DODGE,BLOCK])
        self.assertTrue(all(r["facts"].startswith("对手扫踢第2段。") and r["facts"].endswith("答案：")
                            and r["choices"]==sample["choices"] for r in group))
        self.assertEqual(list(expand([sample],{identity(group[1])})),[])

    def test_blend_is_sum_of_updates_without_cross_terms(self):
        rng=np.random.default_rng(515)
        a,b,c,d=[rng.normal(size=sz) for sz in ((2,7),(6,2),(3,7),(6,3))]
        x,y=blend((a,b),(c,d),.25)
        np.testing.assert_allclose(y@x,.75*(b@a)+.25*(d@c),atol=1e-10)
    def test_pressure_comparisons_preserve_move_and_context(self):
        def example(tag,amount,timer="已结束",action=2):
            return (dict(kind="counterfactual",source="fight",move=action,choices=[BLOCK,DODGE],
                         facts=f"架势{'已' if amount>=50 else '未'}耗过半，{amount}%。闪避冷却{timer}。"+LOW,
                         focus=tag),[1,2] if tag=="escape" else [2,1])
        entries=[example("escape",58),example("cooldown",58,"还剩270毫秒"),example("cover",40),
                 example("cooldown",70,"还剩110毫秒"),example("cover",22,action=3)]
        self.assertEqual(list(pairs(entries)),[(0,1),(0,2)])

    def test_pressure_gradient_invariant_to_action_bias(self):
        logits=np.array([[.6,-.1,4.],[.2,.5,1.]])
        labels=np.array([0,1])
        grad=paired_gradient(logits,labels)
        np.testing.assert_allclose(grad.sum(axis=0),0.)
        np.testing.assert_allclose(grad,paired_gradient(logits+np.array([2.,-1.,7.]),labels))
        def loss():
            return np.logaddexp(0.,5.-(logits[0,0]-logits[0,1])-(logits[1,1]-logits[1,0]))
        for pos in np.ndindex(logits.shape):
            logits[pos] += 1e-5
            up=loss()
            logits[pos] -= 2e-5
            low=loss()
            logits[pos] += 1e-5
            self.assertAlmostEqual((up-low)/2e-5,grad[pos],places=6)

    def test_corrupt_cached_features_rejected_before_fitting(self):
        with tempfile.TemporaryDirectory() as tmp:
            src = Path(tmp)/"train.jsonl"
            src.write_text('{"id":1}\n',encoding="utf8")
            src.with_name("split.json").write_text(json.dumps({"train":{"sha256":digest(src)}}),encoding="utf8")
            meta = dict(capture=True,split=digest(src),rows=1,features=digest(src))
            src.with_suffix(".json").write_text(json.dumps(meta),encoding="utf8")
            src.with_suffix(".bin").write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "feature file changed"):
                list(captured(src,src.with_suffix("")))

    def test_final_layer_gradient(self):
        rng = np.random.default_rng(74)
        x, z, a, b, w = [rng.normal(size=size) for size in [(3,9),(3,7),(2,9),(7,2),(4,7)]]
        def forward():
            y, scale = normalize(z+(x@a.T)@b.T,1e-6)
            prob = softmax(y@w.T)
            return -np.log(prob[:,0]).sum(),y,scale,prob
        _,feature,scale,error=forward()
        error[:,0]-=1
        grads=backward(x,feature,scale,w,error,x@a.T,b)
        for weight,expected in zip([a,b],grads):
            for pos in np.ndindex(weight.shape):
                h=1e-5
                weight[pos]+=h
                plus=forward()[0]
                weight[pos]-=2*h
                minus=forward()[0]
                weight[pos]+=h
                self.assertAlmostEqual(expected[pos],(plus-minus)/(2*h),places=6)

    def test_gguf_real_layer_layout(self):
        with tempfile.TemporaryDirectory() as tmp:
            path=Path(tmp)/"unit.gguf"
            a=np.arange(8960*4).reshape(4,8960)
            b=np.ones((1536,4))
            export_lora(path,a,b)
            ra,rb=read_params(path)
            np.testing.assert_array_equal(ra,a)
            np.testing.assert_array_equal(rb,b)
            head,tensors=layout(path)
            self.assertEqual(head["general.type"],"adapter")
            self.assertEqual(head["adapter.lora.alpha"],4.0)
            self.assertEqual(len(tensors),2)
            for suffix,w in [("a",a),("b",b)]:
                shape,dt,offset=tensors["blk.27.ffn_down.weight.lora_"+suffix]
                self.assertEqual((shape,dt),(w.shape[::-1],0))
                self.assertEqual(offset%32,0)
                got=np.fromfile(path,offset=offset,count=w.size,dtype="<f4")
                np.testing.assert_array_equal(got,w.reshape(-1))

    def test_count_attempts_not_hits(self):
        events=[dict(id=1,step=10,player=True,attack=True,usedAt=30,used="echo_pair"),
                dict(id=2,step=30,player=False,attack=True,originPlan=1,resolvedAt=40,damage=12),
                dict(id=3,step=50,player=False,attack=True,parentPlan=1,resolvedAt=60,damage=0),
                dict(id=4,step=80,player=True,attack=True,usedAt=90,used="mirror_opener"),
                dict(id=5,step=90,player=False,attack=True,originPlan=4,resolvedAt=100,damage=0)]
        self.assertEqual(recent(events[:3],61,0),ONCE+HIT)
        self.assertEqual(recent(events[:3],61,10),ONCE+HIT)
        self.assertEqual(recent(events[:3],61,11),"")
        self.assertEqual(recent(events[:3],61,45),"")
        self.assertEqual(recent(events,100,0),"")
        self.assertEqual(recent(events,101,0),TWICE+FAILED)
        self.assertEqual(recent(events,101,70),ONCE+FAILED)
        self.assertEqual(recent(events,602,0),"")

