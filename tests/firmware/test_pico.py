"""Execute the real firmware against simulated CircuitPython modules, without hardware."""
import pathlib
import struct
import sys
import types
import unittest
from unittest.mock import patch

FIRMWARE = pathlib.Path(__file__).resolve().parents[2] / "firmware" / "raspberry-pi-pico"

class StopSimulation(BaseException):
    pass

def simulate(states, fail_first=False):
    state = {"step": 0, "running": False, "failed": False}
    writes = []
    def sleep(seconds):
        if seconds == 0.1 and not state["running"]:
            state["running"] = True
            return
        state["step"] += 1
        if state["step"] >= len(states):
            raise StopSimulation()
    class Data:
        write_timeout = None
        @property
        def connected(self):
            return states[state["step"]]
        def write(self, packet):
            if fail_first and not state["failed"]:
                state["failed"] = True
                raise OSError("USB detached during write")
            writes.append((state["step"], bytes(packet)))
            return len(packet)
    class I2C:
        def __init__(self, *args, **kwargs): pass
        def try_lock(self): return True
        def unlock(self): pass
        def writeto(self, *args): pass
        def writeto_then_readfrom(self, address, register, output):
            output[:] = struct.pack(">hhh", 0, -16384, 0)
    data = Data()
    modules = {
        "board": types.SimpleNamespace(GP5=5, GP4=4),
        "busio": types.SimpleNamespace(I2C=I2C),
        "usb_cdc": types.SimpleNamespace(data=data),
        "time": types.SimpleNamespace(sleep=sleep, monotonic=lambda: state["step"] * 0.05),
    }
    with patch.dict(sys.modules, modules):
        try:
            exec(compile((FIRMWARE / "code.py").read_text(encoding="utf-8-sig"), "code.py", "exec"), {})
        except StopSimulation:
            pass
    return data, writes

class PicoTests(unittest.TestCase):
    def test_boot_disables_hid_and_keeps_cdc(self):
        calls = []
        with patch.dict(sys.modules, {
            "usb_hid": types.SimpleNamespace(disable=lambda: calls.append("no-hid")),
            "usb_cdc": types.SimpleNamespace(enable=lambda **kwargs: calls.append(kwargs)),
        }):
            exec(compile((FIRMWARE / "boot.py").read_text(encoding="utf-8-sig"), "boot.py", "exec"), {})
        self.assertEqual(calls, ["no-hid", {"console": True, "data": True}])
    def test_reconnect_emits_identity_immediately(self):
        data, writes = simulate([False, True, False, True, True])
        self.assertEqual([step for step, packet in writes if packet[1] == 0x5A], [1, 3])
        self.assertEqual(data.write_timeout, 0.2)
    def test_usb_write_failure_recovers(self):
        _, writes = simulate([True, True, True], fail_first=True)
        self.assertTrue(writes)
        self.assertEqual(writes[0][1][1], 0x5A)
    def test_packets_are_valid_serial_sensor_data(self):
        _, writes = simulate([True, True, True])
        for _, packet in writes:
            self.assertEqual(len(packet), 11)
            self.assertEqual(packet[0], 0x55)
            self.assertEqual(packet[-1], sum(packet[:-1]) & 0xFF)
            self.assertIn(packet[1], (0x51, 0x5A))

if __name__ == "__main__":
    unittest.main()
