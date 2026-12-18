import unittest
from duel_long_pressure_review import compare


def sample():
    row=dict(form=2,gap=.89,forced=98,mode=0,open=1,segments=5,firstHit=15,lastContact=202,
             firstLost=15,lastLost=15,opportunities=1,attempts=2,offered=0,used=0,
             source=0,lastWhenUsed=0,result="None",damage=0,after=0,dealt=0,received=60,late=0)
    more=dict(row,mode=1,lastLost=119,opportunities=2)
    return [row,more,dict(row,mode=2),dict(more,mode=3,attempts=3,offered=212,source=119,
            lastWhenUsed=202,used=222,result="Hit",damage=14,after=222,dealt=20)]


class LongTests(unittest.TestCase):
    def test_one_retry_after_two_interruptions(self):
        result=compare(sample(),False)
        self.assertEqual(result["total"]["both"]["renewed"],1)
        self.assertEqual(result["twice"]["both"]["used"],1)
        self.assertEqual(result["total"]["both"]["direct"],14)
        self.assertEqual(result["natural"]["both"]["count"],0)

    def test_old_interruption_cannot_be_used_twice(self):
        for key,value in (("source",15),("source",0),("opportunities",4),("mode",2),
                          ("lastLost",15),("firstHit",24),("offered",223),("used",0),("late",1),
                          ("lastWhenUsed",217),("damage",23),("result","Miss")):
            rows=sample()
            rows[-1][key]=value
            with self.subTest(key=key):
                with self.assertRaises(ValueError):
                    compare(rows,False)

    def test_incomplete_groups(self):
        for rows in (sample()[:-1],sample()*2):
            with self.assertRaises(ValueError):
                compare(rows,False)
        with self.assertRaises(ValueError):
            compare(sample())


if __name__=="__main__":
    unittest.main()
