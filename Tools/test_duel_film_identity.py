"""Synthetic frame metadata exercises the reader without game assets."""
import struct
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from duel_model_audit import film_markers


def payload(version, action=14, t=210, source=77, kind=1, tag=7, number=3):
    size=139 if version==4 else 125
    head=bytearray(47)
    head[:4]=f"DWM{version}".encode()
    struct.pack_into("<ii",head,39,8,2)
    a,b=bytearray(size+8),bytearray(size+8)
    struct.pack_into("<f",b,0,2.5)
    struct.pack_into("<i",a,112,77)
    struct.pack_into("<Biii",b,111,tag,0,source,number)
    if version==4:
        struct.pack_into("<iHHBB",a,125,77,14,0,2,kind)
        struct.pack_into("<iHHBB",b,125,t,0,action,0,0)
    return head+a+b


class FilmIdentity(unittest.TestCase):
    def read(self, data):
        with TemporaryDirectory() as d:
            path=Path(d)/"clip.dwm"
            path.write_bytes(data)
            return film_markers(path)

    def test_old_and_new_recordings(self):
        for version in (3,4):
            self.assertEqual([[2.5,"mirror_live"]],self.read(payload(version)))

    def test_same_name_different_action_is_invalid(self):
        with self.assertRaisesRegex(ValueError,"Wrong source"):
            self.read(payload(4,action=15))

    def test_discards_future_examples(self):
        with self.assertRaises(ValueError):
            self.read(payload(4,source=211))

    def test_rejects_same_step(self):
        with self.assertRaises(ValueError):
            self.read(payload(4,t=77))

    def test_linked_landing_is_ground(self):
        self.assertEqual([[2.5,"local_followup"]],self.read(payload(4,kind=4,tag=11,number=1)))
        with self.assertRaises(ValueError):
            self.read(payload(4,kind=1,tag=11,number=1))

    def test_rejects_truncation(self):
        for size in (0,12,47,120,-3):
            with self.assertRaises(ValueError):
                self.read(payload(4)[:size])


if __name__=="__main__":
    unittest.main()
