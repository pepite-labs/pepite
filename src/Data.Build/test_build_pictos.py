"""Unit tests for build_pictos.py — run: python -I -m unittest src/Data.Build/test_build_pictos.py
(from the repo root) or ``python -I test_build_pictos.py`` from this folder. Fixtures: tests/ (hand-made)."""
import contextlib
import io
import json
import re
import os
import struct
import sys
import tempfile
import unittest
import urllib.error
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_pictos as B  # noqa: E402

FIX = os.path.join(HERE, "tests")


def load_fixture():
    with open(os.path.join(FIX, "index_fixture.json"), encoding="utf-8") as f:
        idx = B.build_keyword_index(json.load(f))
    readings = B.load_readings(os.path.join(FIX, "lexique_fixture.tsv"))
    return idx, readings


def tiny_png(w=2, h=2):
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + b"\xff" * (w * 3) for _ in range(h))
    return (B.PNG_SIG + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


class MappingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.idx, cls.readings = load_fixture()

    def pick(self, form):
        return B.choose(form, self.readings.get(form, []), self.idx)

    def test_ete_gets_no_picture_aux_none(self):
        # dominant reading = être (verb), not summer; and être/avoir never get a picture (owner decision)
        c = self.pick("été")
        self.assertEqual((c.picto_id, c.rule, c.lemma, c.cgram), (None, "aux-none", "être", "VER"))

    def test_auxiliary_forms_get_no_picture(self):
        R = B.Reading
        cases = {"est": [R("être", "VER", 19418), R("est", "NOM", 82)], "sont": [R("être", "VER", 1449)],
                 "ai": [R("avoir", "AUX", 4902), R("avoir", "VER", 2476)], "a": [R("avoir", "AUX", 6351), R("a", "NOM", 81)],
                 "avait": [R("avoir", "AUX", 3116)], "eu": [R("avoir", "VER", 668)],
                 "avoir": [R("avoir", "AUX", 674), R("avoir", "NOM", 3)],
                 # Lexique splits être over AUX/VER: summed, it beats suivre
                 "suis": [R("suivre", "VER", 1819), R("être", "AUX", 1272), R("être", "VER", 669)]}
        for form, r in cases.items():
            self.assertEqual(B.choose(form, r, self.idx).rule, "aux-none", form)
            self.assertIsNone(B.choose(form, r, self.idx).picto_id, form)
        # a noun whose lemma merely looks like être is untouched
        self.assertIsNone(B.excluded_rule("lune", [R("lune", "NOM", 50)]))

    def test_articles_get_no_picture_art_none(self):
        R = B.Reading
        cases = {"le": [R("le", "ART:def", 18311), R("le", "PRO:per", 3301)], "la": [R("la", "ART:def", 23634)],
                 "les": [R("les", "ART:def", 14662)], "l": [R("l", "ART:def", 78)], "un": [R("un", "ART:ind", 13551)],
                 "une": [R("une", "ART:ind", 9588)], "des": [R("des", "ART:ind", 10625)], "du": [R("du", "ART:def", 6882)],
                 "au": [R("au", "ART:def", 5322)], "aux": [R("aux", "ART:def", 1908)]}
        for form, r in cases.items():
            self.assertEqual(B.choose(form, r, self.idx).rule, "art-none", form)
        self.assertEqual(B.excluded_rule("Des", []), "art-none")       # listed form even without readings
        # elided forms are single letters: never the alphabet picture (« d' » showed a letter D)
        for f in ("d", "j", "s", "n", "y"):
            self.assertEqual(B.excluded_rule(f, [R(f, "PRE", 55)]), "letter-none", f)
        self.assertEqual(self.pick("je")[:2], (70, "form"))              # pronouns keep their picture
        m, ex = {}, {}
        m = B.build_mapping(["été", "le", "maisons"], self.readings, self.idx, {}, (), ex)
        self.assertEqual(sorted(m), ["maisons"])
        self.assertEqual(ex, {"été": "aux-none", "le": "art-none"})

    def test_porte_noun_dominant_kw_rank_0(self):
        c = self.pick("porte")
        self.assertEqual((c.picto_id, c.rule, c.cgram), (20, "form", "NOM"))   # 19 has porte at rank 1

    def test_plural_and_feminine_and_verb_via_lemma(self):
        self.assertEqual(self.pick("maisons")[:2], (30, "lemma"))
        self.assertEqual(self.pick("grande")[:2], (40, "lemma"))   # 41 has "grand" only as a plural
        self.assertEqual(self.pick("mange")[:2], (60, "lemma"))    # keyword "Manger" normalised

    def test_plural_keyword_is_a_form_match(self):
        self.assertEqual(self.pick("portes")[:2], (20, "form-anytype"))   # no Lexique reading → any-type rule
        r = [B.Reading("porte", "NOM", 10.0)]
        self.assertEqual(B.choose("portes", r, self.idx)[:2], (20, "form"))

    def test_tie_break_order(self):
        # 9 flagged, 71 type 1, 99 kw_rank 1, 100 not aac, 102 schematic, 101 < 103
        self.assertEqual(self.pick("lune").picto_id, 101)
        cands = [B.Cand(5, 2, 1, False, True, False), B.Cand(6, 2, 0, False, False, False),
                 B.Cand(7, 2, 0, False, True, True), B.Cand(8, 2, 0, False, True, False),
                 B.Cand(3, 2, 0, False, True, False)]
        self.assertEqual(min(cands, key=B._tiebreak).id, 3)
        # an exact keyword beats a plural (« fils » = son, not the plural of « fil »)
        fils = [B.Cand(2978, 2, 0, True, False, False), B.Cand(9887, 2, 0, False, False, False)]
        self.assertEqual(min(fils, key=B._tiebreak).id, 9887)

    def test_type_rules(self):
        self.assertIsNone(self.pick("pas"))                        # ADV dominant; only a noun picture
        self.assertEqual(self.pick("je")[:2], (70, "form"))        # pronoun filed as type 1 (deviation)
        self.assertFalse(B.compatible("NOM", 1))
        self.assertFalse(B.compatible("VER", 2))
        self.assertTrue(B.compatible("ADJ:num", 2))
        self.assertTrue(B.compatible("NOM", None))
        self.assertEqual(self.pick("zorg")[:2], (90, "form-anytype"))   # single reading, any type

    def test_dominance_threshold(self):
        r = [B.Reading("a", "PRE", 100.0), B.Reading("b", "NOM", 20.0), B.Reading("c", "NOM", 19.99)]
        self.assertEqual([x.lemma for x in B.dominant(r)], ["a", "b"])
        self.assertIsNone(self.pick("vers"))                       # NOM « vers » (60) < 0.2 × 350
        r2 = [B.Reading("vers", "PRE", 350.0), B.Reading("vers", "NOM", 70.0)]
        self.assertEqual(B.choose("vers", r2, self.idx)[:2], (50, "form"))

    def test_flagged_excluded_and_bad_keys_dropped(self):
        self.assertNotIn(9, [c.id for c in self.idx["lune"]])
        self.assertEqual([c.id for c in self.idx["être"]], [11])  # 12 is flagged violence
        for k in ("grand-père", "pomme de terre", "pomme", "aujourd'hui"):
            self.assertNotIn(k, self.idx)

    def test_overrides(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "o.tsv")
            with open(p, "w", encoding="utf-8") as f:
                f.write("# comment\nLune\t100\tcurated\nporte\t-\tno picture\n")
            ov = B.load_overrides(p)
        self.assertEqual(ov, {"lune": 100, "porte": None})
        ex = {}
        m = B.build_mapping(["lune", "porte", "mange"], self.readings, self.idx, ov, (), ex)
        self.assertEqual(m["lune"][:2], (100, "override"))
        self.assertNotIn("porte", m)
        self.assertEqual(ex, {"porte": "override-none"})
        self.assertEqual(m["mange"].picto_id, 60)
        m2 = B.build_mapping(["mange"], self.readings, self.idx, {}, missing={60})
        self.assertNotIn("mange", m2)

    def test_norm(self):
        self.assertEqual(B.norm("Aujourd’Hui"), "aujourd'hui")
        self.assertEqual(B.norm("été"), "été")


class FakeResp(io.BytesIO):
    def __enter__(self):
        return self

    def __exit__(self, *a):
        return False


class FakeOpener:
    def __init__(self, script):
        self.script = script   # id → list of responses (bytes or int HTTP code)
        self.calls = []
        self.urls = []

    def open(self, req, timeout=None):
        pid = int(re.search(r"/pictograms/(\d+)", req.full_url).group(1))
        self.calls.append(pid)
        self.urls.append(req.full_url)
        r = self.script[pid].pop(0)
        if isinstance(r, int):
            hdr = {"Retry-After": "7"} if r == 429 else {}
            raise urllib.error.HTTPError(req.full_url, r, "x", hdr, None)
        return FakeResp(r)


class FetchTests(unittest.TestCase):
    def test_resume_part_ignored_corrupt_refetched_404_and_retry(self):
        good = tiny_png()
        with tempfile.TemporaryDirectory() as d:
            png = os.path.join(d, "png300")
            os.makedirs(png)
            with open(os.path.join(png, "1.png"), "wb") as f:
                f.write(good)                                  # valid → skipped
            with open(os.path.join(png, "2.png.part"), "wb") as f:
                f.write(good[:20])                             # stale .part → ignored, 2 fetched
            with open(os.path.join(png, "3.png"), "wb") as f:
                f.write(b"GIF89a....")                         # corrupt → refetched
            with open(os.path.join(png, "5.png"), "wb") as f:
                f.write(good[:-12])                            # truncated (no IEND) → refetched
            op = FakeOpener({2: [good], 3: [good], 4: [404, 404], 5: [429, good], 6: [404, good]})
            slept = []
            got, skip, miss = B.fetch_images([1, 2, 3, 4, 5, 6], png, os.path.join(d, "m.tsv"),
                                             os.path.join(d, "missing.tsv"), opener=op, delay=0.3,
                                             sleep=slept.append, log=lambda *_: None)
            self.assertEqual((got, skip, miss), (4, 1, [4]))
            self.assertEqual(op.calls, [2, 3, 4, 4, 5, 5, 6, 6])      # 404 on the CDN → one API retry
            self.assertIn("api.arasaac.org", op.urls[-1])
            self.assertIn(7, slept)                             # Retry-After honoured
            self.assertTrue(all(s >= 0.3 for s in slept))
            for i in (2, 3, 5, 6):
                self.assertTrue(B.png_ok(os.path.join(png, f"{i}.png")))
            with open(os.path.join(d, "m.tsv"), encoding="utf-8") as f:
                self.assertEqual(len(f.read().splitlines()), 4)
            with open(os.path.join(d, "missing.tsv"), encoding="utf-8") as f:
                self.assertTrue(f.read().startswith("4\t404"))

    def test_abort_after_consecutive_failures(self):
        with tempfile.TemporaryDirectory() as d:
            op = FakeOpener({1: [500] * 30})
            with self.assertRaises(SystemExit):
                B.fetch_images([1], d, os.path.join(d, "m"), os.path.join(d, "x"), opener=op,
                               sleep=lambda s: None, log=lambda *_: None, max_fail=5)
            self.assertEqual(len(op.calls), 5)

    def test_png_ok(self):
        with tempfile.TemporaryDirectory() as d:
            p = os.path.join(d, "a.png")
            b = bytearray(tiny_png())
            with open(p, "wb") as f:
                f.write(b)
            self.assertTrue(B.png_ok(p))
            b[20] ^= 0xFF                                       # IHDR CRC mismatch
            with open(p, "wb") as f:
                f.write(b)
            self.assertFalse(B.png_ok(p))
            self.assertFalse(B.png_ok(os.path.join(d, "none.png")))


class AttributionTests(unittest.TestCase):
    def test_attribution_fr(self):
        a = B.attribution_fr()
        self.assertIn("Sergio Palao", a)
        self.assertIn("Gouvernement d'Aragon", a)
        self.assertNotIn("{", a)



class PluralTests(unittest.TestCase):
    """0.12.0 I5 (D38): which pictured forms are marked plural (table plural_picto)."""

    def setUp(self):
        C, Ch = B.Cand, B.Choice
        # pictograms: 1 sapin (plural field « sapins »), 2 enfant, 3 « enfants » (its own group picture), 4 lunettes,
        # 5 souris (animal), 6 gens, 7 chat, 8 a second chat picture
        self.idx = {
            "sapin": [C(1, 2, 0, False, True, False)], "sapins": [C(1, 2, 0, True, True, False)],
            "enfant": [C(2, 2, 0, False, True, False)], "enfants": [C(3, 2, 0, False, True, False), C(2, 2, 0, True, True, False)],
            "lunettes": [C(4, 2, 0, False, True, False)], "souris": [C(5, 2, 0, False, True, False)],
            "gens": [C(6, 2, 0, False, True, False)], "chat": [C(7, 2, 0, False, True, False)],
        }
        self.mapping = {
            "sapin": Ch(1, "form", "sapin", "NOM"), "sapins": Ch(1, "form", "sapin", "NOM"),
            "enfant": Ch(2, "form", "enfant", "NOM"), "enfants": Ch(3, "form", "enfant", "NOM"),
            "lunettes": Ch(4, "form", "lunette", "NOM"), "souris": Ch(5, "form", "souris", "NOM"),
            "gens": Ch(6, "form", "gens", "NOM"), "chat": Ch(7, "form", "chat", "NOM"),
            "chats": Ch(8, "lemma", "chat", "NOM"),             # a different picture than the singular's
            "pommes": Ch(9, "lemma", "pomme", "NOM"),          # the singular « pomme » has no picture of its own
            "portes": Ch(10, "lemma", "porter", "VER"),        # pictured for the verb (« tu portes »)
            "paris": Ch(11, "form", "pari", "NOM"),
            "cheveux": Ch(12, "lemma", "cheveu", "NOM"),
        }
        N = {"N"}
        self.analyses = {
            "sapins": [("sapin", N, "p")], "sapin": [("sapin", N, "s")],
            "enfants": [("enfant", N, "p")], "lunettes": [("lunette", N, "p")],
            "souris": [("souris", N, "i"), ("sourire", {"V3_i"}, None)], "gens": [("gens", N, "p")],
            "chats": [("chat", N, "p")], "pommes": [("pomme", N, "p")],
            "portes": [("porte", N, "p"), ("porter", {"V1_it"}, None)],
            "paris": [("pari", N, "p"), ("Paris", {"MP"}, "i")], "cheveux": [("cheveu", N, "p")],
            "fils": [("fil", N, "p"), ("fils", N, "i")],
        }
        self.singulars = {"sapin": {"sapin"}, "enfant": {"enfant"}, "lunette": {"lunette"}, "chat": {"chat"},
                          "pomme": {"pomme"}, "porte": {"porte"}, "pari": {"pari"}, "cheveu": {"cheveu"}}

    def verdict(self, form, never=None, lower=None):
        return B.plural_verdict(form, self.mapping[form], self.analyses, self.singulars, self.mapping, self.idx, never, lower)

    def test_plural_through_the_singular_picture(self):
        r = self.verdict("sapins")
        self.assertEqual((r.plural, r.reason, r.lemma, r.singular), (True, "plural", "sapin", "sapin"))
        # the singular has no picture: chosen through the lemma keyword, still marked
        self.assertEqual(self.verdict("pommes")[2:4], (True, "plural"))

    def test_singular_and_invariable_never_marked(self):
        self.assertEqual(self.verdict("sapin")[2:4], (False, "not-plural-only"))
        self.assertEqual(self.verdict("souris")[2:4], (False, "not-plural-only"))   # souris, bras, nez, prix

    def test_no_singular_and_own_plural_picture(self):
        self.assertEqual(self.verdict("gens")[2:4], (False, "no-singular"))
        self.assertEqual(self.verdict("enfants")[2:4], (False, "own-plural-picture"))   # ARASAAC drew the group
        self.assertEqual(self.verdict("lunettes")[2:4], (False, "own-plural-picture"))
        self.assertEqual(self.verdict("chats")[2:4], (False, "differs-from-singular"))

    def test_verb_picture_name_and_override(self):
        self.assertEqual(self.verdict("portes")[2:4], (False, "picture-not-noun"))
        self.assertEqual(self.verdict("paris", lower={"sapins"})[2:4], (False, "name"))   # « Paris » only with a capital
        self.assertEqual(self.verdict("cheveux", never={"cheveux": "hair"})[2:4], (False, "override-never"))
        self.assertEqual(self.verdict("cheveux", lower={"sapins"})[2:4], (False, "name"))   # exists only with a capital
        self.assertTrue(self.verdict("cheveux").plural)

    def test_verb_homograph_not_marked(self):
        R = B.Reading
        m = dict(self.mapping, portes=B.Choice(10, "form", "porte", "NOM"))
        an, sg = self.analyses, self.singulars
        # « portes »: tu portes (verb) ≥ 20 % of the noun → not marked; a rare verb reading does not count
        r = B.plural_verdict("portes", m["portes"], an, sg, m, self.idx,
                             readings={"portes": [R("porte", "NOM", 40.0), R("porter", "VER", 12.0)]})
        self.assertEqual(r[2:4], (False, "verb-homograph"))
        r = B.plural_verdict("portes", m["portes"], an, sg, m, self.idx,
                             readings={"portes": [R("porte", "NOM", 40.0), R("porter", "VER", 2.0)]})
        self.assertEqual(r[2:4], (True, "plural"))
        # verb readings only (owner 2026-12-10): « cochons » (adjective reading) stays marked
        self.assertFalse(B.verb_homograph([R("cochon", "NOM", 10.0), R("cochon", "ADJ", 8.0)]))
        self.assertTrue(B.verb_homograph([R("porte", "NOM", 40.0), R("porter", "AUX", 9.0)]))

    def test_pick_singular(self):
        self.assertEqual(B.pick_singular("chevaux", ["cheval", "chevau"], {}), "cheval")
        self.assertEqual(B.pick_singular("travaux", ["travail"], {}), "travail")
        self.assertEqual(B.pick_singular("cheveux", ["cheveu"], {}), "cheveu")
        self.assertEqual(B.pick_singular("yeux", ["oeil", "œil"], {"oeil": 1}), "oeil")

    def test_rows_skip_forms_without_a_noun_analysis(self):
        rows = B.plural_rows({"sapins": self.mapping["sapins"], "vite": B.Choice(20, "form", "vite", "ADV")},
                             self.analyses, self.singulars, self.idx)
        self.assertEqual([r.form for r in rows], ["sapins"])

    def test_parse_tag(self):
        self.assertEqual(B.parse_tag(":N:m:p"), ({"N"}, "p"))
        self.assertEqual(B.parse_tag(":N:A:m:i#G#L"), ({"N", "A"}, "i"))
        self.assertEqual(B.parse_tag(":N:f:s;ε"), ({"N"}, "s"))
        self.assertEqual(B.parse_tag(":MP:e:i#C"), ({"MP"}, "i"))
        self.assertEqual(B.parse_tag(":V1_it:Ip:2s")[1], None)

    def test_load_noun_morph_and_overrides(self):
        import sqlite3
        with tempfile.TemporaryDirectory() as d:
            db = os.path.join(d, "g.sqlite")
            con = sqlite3.connect(db)
            con.executescript("""CREATE TABLE lemma(id INTEGER PRIMARY KEY, lemma TEXT);
                CREATE TABLE tag(id INTEGER PRIMARY KEY, tag TEXT UNIQUE, bits INTEGER, bits2 INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE morph(form TEXT, lemma_id INTEGER, tag_id INTEGER);
                INSERT INTO lemma VALUES (1,'sapin'),(2,'Paris'),(3,'sœur');
                INSERT INTO tag VALUES (1,':N:m:s',0,0),(2,':N:m:p',0,0),(3,':MP:e:i#C',0,0),(4,':N:f:s',0,0),(5,':N:f:p',0,0);
                INSERT INTO morph VALUES ('sapin',1,1),('sapins',1,2),('Paris',2,3),('sœur',3,4),('sœurs',3,5);""")
            con.commit()
            con.close()
            analyses, singulars = B.load_noun_morph(db)
            p = os.path.join(d, "never.tsv")
            with open(p, "w", encoding="utf-8") as f:
                f.write("# comment\nCheveux\tnever\thair\n")
            self.assertEqual(B.load_plural_overrides(p), {"cheveux": "hair"})
            with open(p, "w", encoding="utf-8") as f:
                f.write("cheveux\talways\n")
            with self.assertRaises(SystemExit):
                B.load_plural_overrides(p)
        self.assertEqual(analyses["sapins"], [("sapin", {"N"}, "p")])
        self.assertEqual(singulars["sapin"], {"sapin"})
        self.assertNotIn("Paris", singulars)
        # « sœurs » (French.lex) is also found as « soeurs », the prediction lexicon's spelling, and is marked
        self.assertEqual(analyses["soeurs"], [("sœur", {"N"}, "p")])
        self.assertEqual(singulars["sœur"], {"sœur", "soeur"})
        m = {"soeur": B.Choice(7, "form", "soeur", "NOM"), "soeurs": B.Choice(7, "lemma", "soeur", "NOM")}
        r = B.plural_verdict("soeurs", m["soeurs"], analyses, singulars, m, {})
        self.assertEqual((r.plural, r.singular), (True, "soeur"))


class DataPathTest(unittest.TestCase):
    """D18: no bulk-data default under the source tree; a clear error instead."""

    def setUp(self):
        self._env = {k: os.environ.pop(k, None) for k in ("PREDICT_PICTOS_RAW", "PREDICT_CORPUS_DIR")}

    def tearDown(self):
        for k, v in self._env.items():
            if v is not None:
                os.environ[k] = v

    def test_raw_is_required(self):
        err = io.StringIO()
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(err):
            B.main(["fetch-index"])
        self.assertIn("PREDICT_PICTOS_RAW", err.getvalue())

    def test_report_needs_the_held_out_texts(self):
        err = io.StringIO()
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(err):
            B.main(["--raw", "x", "report", "--db", "y"])
        self.assertIn("PREDICT_CORPUS_DIR", err.getvalue())


if __name__ == "__main__":
    unittest.main()
