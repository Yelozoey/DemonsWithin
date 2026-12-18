from duel_return_review import compare
import unittest


def case(retry=False):
    return dict(form=2,gap=1.14,plan="long",lead=-1,arm="retry" if retry else "spent",first=18,
                loss=12,opener=1,segments=3,launched=10,interrupted=18,offer=77 if retry else 0,
                pose="Recovery" if retry else "",contact=68 if retry else 0,offerGap=1.2 if retry else 0,
                restore=82 if retry else 0,version=12 if retry else -1,outcome="Hit" if retry else "None",
                damage=15 if retry else 0,dealt=28 if retry else 0,received=24,
                after=82 if retry else 0,late=0)


class ReturnCheck(unittest.TestCase):
    def test_only_first_attack_counts(self):
        result=compare([case(),case(True)],False)
        self.assertEqual(result["arms"]["retry"]["direct"],15)
        self.assertEqual(result["natural"]["retry"]["dealt"],28)

    def test_hidden_wait_or_attack(self):
        for delta in (dict(offer=75),dict(offerGap=1.96),dict(offer=0),
                      dict(pose="Windup"),dict(plan="one"),dict(interrupted=0),dict(restore=0),
                      dict(outcome="Dodged"),dict(late=1),dict(segments=1),dict(first=17)):
            with self.subTest(delta=delta):
                with self.assertRaises(ValueError):
                    compare([case(),dict(case(True),**delta)],False)

    def test_same_until_opportunity(self):
        with self.assertRaises(ValueError):
            compare([case(), dict(case(),arm="retry",received=25)],False)
        with self.assertRaises(ValueError):
            compare([case(),case(),case(True)],False)

    def test_departure_requires_an_actual_move(self):
        items=[dict(case(x),plan="side",requested=47,departed=49,exitKind="dodge") for x in (False,True)]
        self.assertEqual(compare(items,False)["matched"],1)
        for delta in [dict(exitKind="guard"),dict(requested=0),dict(departed=46)]:
            with self.assertRaises(ValueError):
                compare([items[0],dict(items[1],**delta)],False)

    def test_silence(self):
        with self.assertRaises(ValueError):
            compare([dict(case(x),plan="none") for x in (False,True)],False)
        no=[dict(case(),arm=a,plan="none",first=0,loss=0,opener=0,segments=0,launched=0,
                 interrupted=0,received=0) for a in ("spent","retry")]
        self.assertEqual(compare(no,False)["matched"],1)


if __name__=="__main__":
    unittest.main()
