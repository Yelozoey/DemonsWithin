"""A late second contact must not be lost in the previous aggregate verdict."""
import copy
import unittest

from duel_impact_review import contacts, details, verify_impacts, EVIDENCE, last_result


def samples():
    rows, strikes = [], []
    for number, start in enumerate((100, 300, 500), 1):
        first = "Dodged" if number == 1 else "Guarded"
        last = "Hit" if number == 1 else "Guarded"
        row = dict(id=number, actorVersion=number+3, segment=1, attack=True, player=True, action="spin",
                   asset="kick", openingNumber=number, step=start, firstImpact=start+20, secondImpact=start+36,
                   firstResult=first, secondResult=last, impacts=2, firstDamage=0 if number==1 else 1,
                   secondDamage=6 if number==1 else 1, selection={"tactic":"cover_string"},
                   receivedAt=start+5, appliedAt=start+12, usedAt=0)
        for n,key in enumerate(["first","second"]):
            strikes.append(dict(attacker="Player", step=row[key+"Impact"], clip="kick", window=n,
                                result=row[key+"Result"], lost=row[key+"Damage"]))
        rows.append(row)
    rows[-1].update(priorImpact=1, latestImpact=2, expectedGap=16, guardReadFrom=521, guardReadLast=536,
                    defenseVersion=6, defenseDelayMs=235, defensePrior=0, defenseSeen=512,
                    observation=EVIDENCE+"上次两下都挡住。", options=[{"tactic":"cover_string"},
                                                                 {"tactic":"leave_string"}],
                    defenseBasis="repeat", usedAt=512)
    return rows, dict(strikes=strikes, fixedStepSeconds=.02)


class ImpactReview(unittest.TestCase):
    def test_same_defensive_loss_is_a_reason_to_continue_only_after_block(self):
        rows, match = samples()
        rows = rows[:2]
        match["strikes"] = match["strikes"][:4]
        old, current = rows
        old["segment"] = current["segment"] = 2
        current.update(repeatGuardSource=1, repeatGuardFrom=321, repeatGuardLast=336,
                       usedAt=312, defenseSeen=312, used="cover_string", postureAtDefense=.53,
                       defenseVersion=5, defenseBasis="string", defensePrior=288, defenseDelayMs=200)
        # A real contact on the previous segment is mandatory for a string defense.
        prior = dict(old, id=2, step=272, actorVersion=9, segment=1, asset="start",
                     openingNumber=2, firstImpact=288, secondImpact=0, firstResult="Hit", secondResult="",
                     impacts=1, firstDamage=7, secondDamage=0)
        current["id"] = 3
        rows.insert(1, prior)
        match["strikes"].insert(2, dict(attacker="Player",step=288,clip="start",result="Hit",lost=7))
        self.assertEqual([], verify_impacts(rows, match))
        data, totals = details("valid", rows, match)
        self.assertEqual((data[-1]["repeatSource"], totals["repeatStopped"]), (1, 1))
        for field, bad in (("repeatGuardSource", 0), ("repeatGuardSource", 2), ("repeatGuardFrom", 320),
                           ("repeatGuardLast", 337), ("postureAtDefense", .73), ("used", "leave_string"),
                           ("usedAt", 0), ("openingNumber", 1), ("step", 296), ("actorVersion", 4)):
            altered = copy.deepcopy(rows)
            altered[-1][field] = bad
            self.assertTrue(verify_impacts(altered, match), field)
        for key, val in (("firstResult","Hit"), ("secondResult","Guarded"), ("secondDamage",0)):
            altered = copy.deepcopy(rows)
            events = copy.deepcopy(match)
            altered[0][key] = val
            events["strikes"][0 if key=="firstResult" else 1]["lost" if key=="secondDamage" else "result"] = val
            self.assertTrue(verify_impacts(altered, events), key)
        shortened = copy.deepcopy(rows)
        shortened[-1].update(impacts=1, secondImpact=0, secondResult="", secondDamage=0)
        match["strikes"].pop()
        self.assertEqual([], verify_impacts(shortened, match))
        self.assertEqual(details("no_second", shortened, match)[1]["repeatNoSecond"], 1)

    def test_late_loss_and_success(self):
        rows,match=samples()
        self.assertEqual([],verify_impacts(rows,match))
        data, totals=details("trial",rows,match)
        self.assertEqual(data[0]["results"], "Dodged/Hit")
        self.assertEqual((totals["guard"],totals["dodgeLoss"],totals["keptGuarded"],
                          totals["allStopped"]),(2,6,1,1))

    def test_only_real_local_cover_and_separate_later_attack(self):
        rows,match=samples()
        m=rows[-1]
        m.update(prepareAt=512,prepareDelayMs=235,defenseSeen=0,usedAt=552)
        m["selection"]["tactic"]="echo_pair"
        e=dict(step=512,move="guard",source="Local",planId=0)
        match["opponentBehaviors"]=[e]
        self.assertEqual([],verify_impacts(rows,match))
        for key,v in (("usedAt",512),("prepareDelayMs",260),("defenseSeen",512)):
            copy_rows=copy.deepcopy(rows)
            copy_rows[-1][key]=v
            self.assertTrue(verify_impacts(copy_rows,match))
        e.update(source="LLM",planId=3)
        self.assertTrue(verify_impacts(rows,match))

    def test_long_step_is_only_for_expensive_repeated_guard(self):
        rows,match=samples()
        m=rows[-1]
        m.update(wideDefense=True,postureAtDefense=.85,guardReadFrom=0,guardReadLast=0,
                 firstResult="Dodged",firstDamage=0,secondResult="Hit",secondDamage=6)
        match["strikes"][-2].update(result="Dodged",lost=0)
        match["strikes"][-1].update(result="Hit",lost=6)
        m["selection"]["tactic"]="leave_string"
        match["opponentBehaviors"]=[dict(step=512,move="dodge",source="LLM",planId=3)]
        self.assertEqual([],verify_impacts(rows,match))
        m["postureAtDefense"]=.5
        self.assertTrue(verify_impacts(rows,match))

    def test_no_counting_early_or_misreported_defenses(self):
        rows,match=samples()
        for field,invalid in (("firstResult","Hit"),("secondImpact",537),("secondDamage",77),("impacts",3),
                              ("defenseSeen",510),("priorImpact",2),("guardReadFrom",520),("guardReadLast",537),
                              ("expectedGap",12),("defenseVersion",8),("defenseDelayMs",130)):
            with self.subTest(field=field):
                changed=copy.deepcopy(rows)
                changed[-1][field]=invalid
                self.assertTrue(verify_impacts(changed,match))

    def test_observation_is_grounded_in_contacts_and_menu(self):
        rows,match=samples()
        for field,value in (("observation",EVIDENCE+"上次两下都挨打。"), ("observation",""),
                            ("options",[{"tactic":"cover_string"}]),("defensePrior",120)):
            with self.subTest(field=field):
                altered=copy.deepcopy(rows)
                altered[-1][field]=value
                self.assertTrue(verify_impacts(altered,match))
        rows[0]["observation"]=EVIDENCE+"上次两下都挨打。"
        self.assertTrue(verify_impacts(rows,match))

    def test_loss_descriptions_distinguish_hit_and_guard_damage(self):
        self.assertIn("闪开头",last_result("Dodged","Hit"))
        self.assertIn("挡住头",last_result("Guarded","Hit"))
        self.assertIn("只有头",last_result("Hit","Dodged"))
        self.assertIn("两下都挡住",last_result("Guarded","Guarded"))
        self.assertIn("没被直接",last_result("Guarded","Dodged"))

    def test_proof_must_precede_prediction(self):
        rows,match=samples()
        rows[-1]["defenseBasis"]="string"
        self.assertTrue(verify_impacts(rows,match))
        rows[-1]["defenseBasis"]="repeat"
        rows[-1]["latestImpact"]=3
        self.assertTrue(verify_impacts(rows,match))

    def test_distinct_starts_and_no_duplicate_hits(self):
        rows,match=samples()
        self.assertEqual(3,len(contacts(rows,match["strikes"])))
        with self.assertRaises(ValueError):
            contacts(rows,[match["strikes"][0]]*2)
        rows[-1]["asset"]="other"
        with self.assertRaises(ValueError):
            contacts(rows,match["strikes"])


if __name__=="__main__":
    unittest.main()
