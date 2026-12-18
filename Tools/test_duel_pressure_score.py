"""A hit during an existing string is not a new opener or a free decision."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).parent/"DuelLearning"))
from pressure_score import episodes, summarize, restored, retry_summary


def attack(index, step, player=True, segment=1, hit=0):
    return dict(id=index, step=step, player=player, attack=True, segment=segment, actorVersion=index+30,
                strike="Interrupted" if hit else "Hit", interruptedBy=hit, damage=0 if hit else 10)


def contact(step, who="Player", result="Hit"):
    return dict(step=step, attacker=who, result=result, space="Ground")


class PressureTests(unittest.TestCase):
    def setUp(self):
        self.moves = [attack(1,5), attack(2,16,False,1,3), attack(3,27,True,2)]
        self.s = [contact(12),contact(37,result="Guarded")]
        self.w = dict(contact=37,version=33,segment=2,result="Guarded",
                      sampled=40,locked=6,airborne=0,unsafePose=1,far=4,close=29,
                      spent=29,timing=0,waiting=2,still=14,moving=13,guarding=2,trying=0,
                      freeAt=44,closeAt=49,closeCm=111,firstGuard=55,firstIntent=0,
                      pose="Recovery",firstChoice="None")
        self.end = 129

    def read(self, detailed=False):
        d = dict(fixedStepSeconds=.02, step=self.end, strikes=self.s,
                 playerStarts=[m for m in self.moves if m["player"]])
        report = dict(moves=self.moves,contactWindows=[self.w] if detailed else [])
        return list(episodes("trial",report,d,detailed))

    def test_terminal_guard_counts_once(self):
        facts=summarize(self.read(True))
        self.assertEqual(facts["outcomes"],{"slow":1})
        self.assertEqual([facts[k] for k in ("lateVerifiedStops","lateClose","lateQuiet","lateSpent")],[1]*4)
        self.assertEqual(facts["lateFrames"]["still"],14)

    def test_two_contacts_one_first_segment(self):
        self.moves=self.moves[:1]
        self.assertEqual(self.read(),[])

    def test_no_last_hit_or_follow_up_missed(self):
        self.s[0]["result"]="Guarded"
        self.assertEqual(self.read(),[])
        self.s=[contact(12)]
        self.assertEqual(self.read(),[])

    def test_right_censor_and_same_step(self):
        self.end=67
        self.assertEqual(self.read()[0]["verdict"],"end")
        self.moves.extend([attack(4,66),attack(5,66,False)])
        self.assertEqual(self.read()[0]["verdict"],"new")
        self.assertEqual(self.read()[0]["answerDamage"],0)

    def test_first_return_and_trade(self):
        self.moves.append(attack(4,77,False))
        self.assertEqual(self.read()[0]["beforeNextMs"],800)
        self.assertEqual(self.read()[0]["verdict"],"replied")
        self.s.append(contact(37,"Demon"))
        self.assertEqual(self.read()[0]["verdict"],"exchange")
        self.assertEqual(self.read()[0]["answerDamage"],0)

    def test_bad_pressure_proof(self):
        for k,bad in (("pose","Windup"),("sampled",41),("close",13),("freeAt",37),
                      ("version",32),("contact",36),("firstIntent",59),("spent",30),("still",-1)):
            with self.subTest(key=k):
                good=self.w[k]
                self.w[k]=bad
                with self.assertRaises(ValueError):
                    self.read(True)
                self.w[k]=good


    def retries(self,execute=True,change=None,other=None):
        actions=list(self.moves)
        actions[1]=dict(actions[1],resolvedAt=37)
        physical=list(self.s)
        physical[1]=contact(37)
        w=dict(self.w,sampled=15,locked=6,airborne=0,unsafePose=1,far=4,close=4,
               spent=0,timing=0,waiting=2,still=2,moving=1,guarding=0,trying=1,firstGuard=0,firstIntent=52,
               result="Hit",retryFirst=5,retryHit=37,retryAt=49,retryLast=52,retryTaken=52 if execute else 0)
        if execute:
            actions.append(attack(4,52,False))
        if other:
            actions.extend(other)
        if change:
            w.update(change)
        d=dict(fixedStepSeconds=.02,step=self.end,strikes=physical,
               playerStarts=[m for m in actions if m["player"]])
        return list(restored("sample",dict(moves=actions,contactWindows=[w]),d))

    def test_restored_attack_and_offer(self):
        r=self.retries()
        self.assertEqual((r[0]["actionId"],r[0]["elapsedMs"],r[0]["interruptedBy"]),(4,300,3))
        self.assertEqual(retry_summary(r)["damage"],10)
        self.assertEqual(retry_summary(self.retries(False))["started"],0)
        with self.assertRaises(ValueError):
            retry_summary(r+r)

    def test_not_attributed_to_a_new_opener(self):
        same=self.retries(False,other=[attack(4,52),attack(5,52,False)])
        self.assertTrue(same[0]["simultaneous"])
        self.assertEqual(same[0]["otherAttack"],5)
        self.assertEqual(retry_summary(same)["damage"],0)
        with self.assertRaises(ValueError):
            self.retries(other=[attack(5,51)])

    def test_missing_or_displaced_attack_is_not_a_retry(self):
        with self.assertRaises(ValueError):
            self.retries(False,dict(retryTaken=52))
        with self.assertRaises(ValueError):
            self.retries(other=[attack(5,51,False)])
        self.moves[1]["interruptedBy"]=1
        with self.assertRaises(ValueError):
            self.retries()

    def test_restore_needs_same_chain_and_valid_clock(self):
        for key,bad in (("retryAt",43),("retryFirst",6),("retryTaken",51),("retryLast",79),
                        ("retryHit",12),("retryFirst",27),("retryAt",53)):
            with self.subTest(key=key):
                with self.assertRaises(ValueError):
                    self.retries(True,{key:bad})


if __name__=="__main__":
    unittest.main()
