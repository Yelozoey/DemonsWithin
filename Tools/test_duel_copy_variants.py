"""Disallow copied source leakage and collapse to a single counter answer."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from corpus import COPY, LINK, COUNTER, SWITCH, LOW, BLOCK, DODGE, label
from copy_data import alternatives, groups
from duel_switch_review import fact


def row(streak=2,period=3,pair=False):
    source=fact(3,period)+f"当前流式已连续起手{streak}次。拳势起手重复{streak}次。"
    if pair:source+="常接同样第二招。"
    choices=[LINK if pair else COPY,SWITCH,COUNTER]
    topic,target=label(source,choices)
    return dict(kind="observed",source="trial",move=4,step=410,id=42,instruction="实战",
                facts=source,choices=choices,focus=topic,target=target)


class CopyDecisions(unittest.TestCase):
    def test_both_copy_forms_and_change(self):
        for pair in (True,False):
            r=row(pair=pair)
            out=alternatives(r)
            self.assertEqual([r["target"]for r in out],[LINK if pair else COPY,COUNTER,COUNTER])
            self.assertEqual(list(groups(out)),[out])
            self.assertEqual(out[0]["choices"],out[1]["choices"])
            for item in out:
                self.assertEqual(label(item["facts"]+LOW,[*item["choices"],BLOCK,DODGE])[1],BLOCK)

    def test_no_overlay_on_real_feedback_or_invalid_period(self):
        r=row()
        for example in (dict(r,facts=r["facts"]+"我刚模仿一次，最近一次打中了。"),
                        row(3,3),row(1,2),dict(r,choices=[SWITCH,COPY]),dict(r,kind="portrait")):
            self.assertEqual(alternatives(example),[])

    def test_reject_incomplete_mismatched_triplets(self):
        a,b,c=alternatives(row())
        for changed in ([a,b],[a,b,b],[a,b,dict(c,facts=c["facts"]+"增加分支")],
                        [dict(a,source="other"),b,c],[a,dict(b,target=LINK),c],
                        [a,b,dict(c,choices=c["choices"][::-1])]):
            with self.assertRaises(ValueError):
                list(groups(changed))
