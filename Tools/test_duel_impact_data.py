"""Controlled comparisons must measure a change of decision, not a different menu."""
from pathlib import Path
import itertools
import json
import random
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).parent / "DuelLearning"))
from corpus import (BLOCK, DODGE, COUNTER, LINK, DOUBLE, EXPOSED, PROTECTED, DANGER,
                    digest, identity, label, HIGH)
from impact_data import append, probes, status, variants, write
from worker import load
from impact_score import summarize
try:
    import numpy as np
except ImportError:
    np=None
else:
    from fit_impacts import correction, project, learn_features, keep


def example():
    choices=[BLOCK,DODGE,LINK,COUNTER]
    facts="对手旋踢第1段。常接同样第二招。"+DOUBLE+PROTECTED[0]+status(0,0)+"答案："
    return dict(id=1,source="actual",move=41,step=1800,kind="observed",facts=facts,
                instruction="对战",choices=choices,focus="pair",target=LINK)


class Response(unittest.TestCase):
    def test_success_gives_mirror_a_turn(self):
        x=example()
        for result,spent in itertools.product(EXPOSED+PROTECTED,(0,48,50,71)):
            facts="常接同样第二招。"+DOUBLE+result+status(spent,0)
            self.assertEqual(BLOCK if result in EXPOSED else LINK,label(facts,x["choices"])[1])
        self.assertEqual(COUNTER,label("最近一次没打中。"+x["facts"],x["choices"])[1])

    def test_guard_break_boundary_and_unavailable_dodge(self):
        row=example()
        for result in EXPOSED+PROTECTED:
            head="常接同样第二招。"+DOUBLE+result
            self.assertEqual(("escape",DODGE),label(head+status(72,0),row["choices"]))
            self.assertEqual(("cooldown",BLOCK),label(head+status(72,20),row["choices"]))
        self.assertEqual(("escape",DODGE),label(HIGH,[BLOCK,DODGE]))
        self.assertEqual(LINK,label(row["facts"],[LINK,COUNTER])[1])
        with self.assertRaises(ValueError):
            status(120,0)

    def test_never_train_on_answer_or_later_damage(self):
        row=example()
        changed=dict(row,answer="future",lost=14,usedAt=2000)
        def select(r):
            return [(x["facts"],x["focus"],x["target"],x["choices"])
                    for x in variants(r,random.Random(31),True)]
        self.assertEqual(select(row),select(changed))
        self.assertEqual(6,len(select(row)))
        self.assertEqual([BLOCK,BLOCK,BLOCK,LINK,DODGE,BLOCK],[x[2] for x in select(row)])
        with self.assertRaises(ValueError):
            select(dict(row,choices=[BLOCK,LINK]))

    def test_complete_six_and_no_shortcuts(self):
        group=[dict(row,base=BLOCK,candidate=row["target"],before=82,after=86)
               for row in variants(example(),random.Random(88),True)]
        score=summarize(group,True)
        self.assertEqual((0,1),(score["base"]["correct_groups"],score["candidate"]["correct_groups"]))
        self.assertEqual(4,score["base"]["total"]["correct"])
        with self.assertRaises(ValueError):
            summarize(group[:-1],True)
        for key,value in (("choices",[BLOCK,DODGE]),("target",DODGE),("facts",group[4]["facts"]),
                          ("instruction","changed"),("control",0)):
            with self.subTest(key=key):
                with self.assertRaises(ValueError):
                    summarize(group[:2]+[dict(group[2],**{key:value})]+group[3:],True)

    def test_probe_split_is_independent_and_reproducible(self):
        with tempfile.TemporaryDirectory() as temp:
            folder=Path(temp)
            sample=folder/"live.jsonl"
            info=write([example()],sample)
            (folder/"split.json").write_text(json.dumps({"live":info}))
            for n in ("a","b"):
                probes(sample,folder/n,[])
            a,b=(folder/n/"impact.jsonl" for n in ("a","b"))
            self.assertEqual(digest(a),digest(b))
            rows=load(a)
            self.assertEqual(6,len({identity(i) for i in rows}))
            self.assertTrue(all(row["choices"]==example()["choices"] for row in rows))
            self.assertNotIn(identity(example()),[identity(x) for x in rows])
            probes(sample,folder/"c",[a])
            self.assertFalse(set(map(identity,rows)) & set(map(identity,load(folder/"c"/"impact.jsonl"))))
            self.assertFalse(append([],dict(example(),choices=[LINK,COUNTER]),{identity(example())}))


@unittest.skipIf(np is None, "fit requires NumPy")
class ImpactFit(unittest.TestCase):
    def test_margin_has_zero_sum_and_ignores_masked_actions(self):
        scores=np.array([[0.,2.,2.,-1e8],[1.,0.,8.,-1e8],[2.,-9.,-4.,0.]])
        targets=np.array([0,2,3])
        change=correction(scores,targets,2.)
        self.assertTrue(np.allclose(change[0],[8/3,-4/3,-4/3,0]))
        self.assertTrue(np.allclose(change[1],0))
        self.assertTrue(np.allclose(change.sum(axis=1),0))
        for j,t in enumerate(targets):
            values=scores[j]+change[j]
            self.assertGreaterEqual(values[t]-max(np.delete(values,t)),2.-1e-6)
        with self.assertRaises(ValueError):
            correction(scores,np.array([3,0,0]),2.)

    def test_protect_unrelated_actions_and_fit_both_targets(self):
        rng=np.random.default_rng(30)
        w=rng.normal(size=(6,24))
        change=project(w,[0,1,2,3,4,5],[2,4])
        self.assertTrue(np.allclose(w@change,np.eye(6)[:,[2,4]]))
        x=rng.normal(size=(9,24))
        y=rng.normal(size=(9,2))
        a=learn_features(x,y,1e-6)
        self.assertTrue(np.allclose(x@a.T,y,atol=2e-5))
        with self.assertRaises(ValueError):
            project(np.ones((3,5)),[0,1,2],[0])

    def test_cannot_trade_away_prior_ability(self):
        start=dict(paired=.9,correct=dict(prior_observed=10,impact_observed=0,impact_counterfactual=0))
        win=dict(paired=.92,correct=dict(prior_observed=10,impact_observed=2,impact_counterfactual=5),
                 rms_ratio=.15,max_ratio=.52)
        self.assertTrue(keep(win,start))
        self.assertFalse(keep(dict(win,rms_ratio=.18),start))
        self.assertFalse(keep(dict(win,max_ratio=.55),start))
        self.assertFalse(keep(dict(win,paired=.89),start))
        win["correct"]["prior_observed"]=9
        self.assertFalse(keep(win,start))


if __name__=="__main__":
    unittest.main()
