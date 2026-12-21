import sys
import unittest
import uuid
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"scripts"))
from campus_parking_camera import CampusAccessClient, CameraApiError


class CameraClientTests(unittest.TestCase):
    def setUp(self):
        self.client=CampusAccessClient("entry","d"*64)
        self.sid=str(uuid.uuid4())

    def open(self):
        with patch.object(self.client,"_post",return_value={
            "sessionId":self.sid,"nextSequence":1,"expiresAfterSeconds":60
        }) as post:
            self.client.open_session()
            post.assert_called_once_with("sessions")

    def test_sequence(self):
        self.open()
        with patch.object(self.client,"_post",return_value={
            "status":"Collecting","observations":1,"gateActuationEnabled":False,"eventId":None
        }) as post:
            self.client.submit(b"jpeg-1")
            self.client.submit(b"jpeg-2")
            self.assertEqual(post.call_args_list[0].args,(f"sessions/{self.sid}/frames/1",b"jpeg-1"))
            self.assertEqual(post.call_args_list[1].args,(f"sessions/{self.sid}/frames/2",b"jpeg-2"))

    def test_rejected_gate_flag(self):
        self.open()
        with patch.object(self.client,"_post",return_value={
            "status":"Collecting","observations":1,"gateActuationEnabled":True
        }):
            with self.assertRaises(CameraApiError): self.client.submit(b"jpeg")

    def test_missing_session(self):
        with self.assertRaises(ValueError): self.client.submit(b"jpeg")

    def test_invalid_key(self):
        with self.assertRaises(ValueError): CampusAccessClient("entry","short")

    def test_event_id(self):
        self.open()
        with patch.object(self.client,"_post",return_value={
            "status":"AwaitingReview","observations":3,"gateActuationEnabled":False,"eventId":"invalid"
        }):
            with self.assertRaises(CameraApiError): self.client.submit(b"jpeg")

    def test_invalid_session(self):
        with patch.object(self.client,"_post",return_value={
            "sessionId":"invalid","nextSequence":1,"expiresAfterSeconds":60
        }):
            with self.assertRaises(CameraApiError): self.client.open_session()

    def test_replay_consumes_sequence(self):
        self.open()
        with patch.object(self.client,"_post",side_effect=CameraApiError(409,"replayed_frame")):
            with self.assertRaises(CameraApiError): self.client.submit(b"jpeg")
        self.assertEqual(self.client.sequence,1)

if __name__=="__main__": unittest.main()
