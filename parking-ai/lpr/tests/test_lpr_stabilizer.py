import sys
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
from lpr_stabilizer import Stabilizer, StabilizationConfig, box_iou


def plate(reg='ABC 123', box=(0,0,100,50), status='Candidate'):
    return {'registration':reg,'detector_box':box,'status':status,'valid_format':True}


def result(*rows):
    return {'detected_plates':len(rows),'registrations':list(rows)}


class StabilizerTests(unittest.TestCase):
    def setUp(self):
        self.s = Stabilizer()

    def test_consensus(self):
        for t in (0,.2):
            self.assertEqual(self.s.observe(result(plate()),t)['status'],'Collecting')
        r=self.s.observe(result(plate()),.4)
        self.assertEqual(r['status'],'StableCandidate')
        self.assertFalse(r['authorization_enabled'])

    def test_different_registration(self):
        self.s.observe(result(plate()),0)
        self.assertEqual(self.s.observe(result(plate('XYZ 456')),.2)['observations'],1)

    def test_gap(self):
        self.s.observe(result(plate()),0)
        self.assertEqual(self.s.observe(result(plate()),1.1)['observations'],1)

    def test_multiple(self):
        self.s.observe(result(plate()),0)
        self.assertEqual(self.s.observe(result(plate(),plate()),.2)['status'],'ReviewMultiplePlates')
        self.assertEqual(self.s.observe(result(plate()),.4)['observations'],1)

    def test_no_plate(self):
        self.s.observe(result(plate()),0)
        self.assertEqual(self.s.observe(result(),.2)['status'],'NoPlate')
        self.assertEqual(self.s.count,0)

    def test_invalid(self):
        self.assertEqual(self.s.observe(result(plate(status='UnsupportedCharacter')),0)['status'],'ReviewInvalidCandidate')

    def test_spatial_jump(self):
        self.s.observe(result(plate()),0)
        self.assertEqual(self.s.observe(result(plate(box=(200,0,300,50))),.2)['observations'],1)

    def test_continuous_duplicate(self):
        for i in range(35):
            r=self.s.observe(result(plate()),i*.2)
            if i>2: self.assertEqual(r['status'],'DuplicateSuppressed')

    def test_cooldown_and_reentry(self):
        for t in (0,.2,.4): self.s.observe(result(plate()),t)
        self.s.observe(result(),.6)
        for t in (.8,1,1.2): r=self.s.observe(result(plate()),t)
        self.assertEqual(r['status'],'DuplicateSuppressed')
        self.s.observe(result(),5.6)
        for t in (5.8,6,6.2): r=self.s.observe(result(plate()),t)
        self.assertEqual(r['status'],'StableCandidate')

    def test_bad_timestamp(self):
        self.s.observe(result(),1)
        with self.assertRaises(ValueError): self.s.observe(result(),1)

    def test_config(self):
        with self.assertRaises(ValueError): StabilizationConfig(observations=1)

    def test_malformed(self):
        self.assertEqual(self.s.observe({'detected_plates':1,'registrations':[]},0)['status'],'ReviewMalformedResult')

if __name__=='__main__': unittest.main()
