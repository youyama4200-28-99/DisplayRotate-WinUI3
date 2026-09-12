"""Raspberry Pi Pico + MPU-6050 adapter for DisplayRotate.

Wiring (Pico physical pin numbers):
  MPU-6050 VCC -> Pico 3V3(OUT), pin 36
  MPU-6050 GND -> Pico GND, pin 38
  MPU-6050 SDA -> Pico GP4, pin 6
  MPU-6050 SCL -> Pico GP5, pin 7

The firmware emits WIT-compatible 0x55/0x51 packets over the USB CDC data
port. DisplayRotate can therefore use the same validated parser for either
the Pico adapter or a native WitMotion sensor.
"""

import struct
import time
import board
import busio
import usb_cdc


MPU6050_ADDRESS = 0x68
REG_PWR_MGMT_1 = 0x6B
REG_CONFIG = 0x1A
REG_ACCEL_CONFIG = 0x1C
REG_ACCEL_XOUT_H = 0x3B


i2c = busio.I2C(board.GP5, board.GP4, frequency=400_000)
while not i2c.try_lock():
    pass

try:
    # Wake the device, apply a modest low-pass filter and select +/-2 g.
    i2c.writeto(MPU6050_ADDRESS, bytes((REG_PWR_MGMT_1, 0x00)))
    time.sleep(0.1)
    i2c.writeto(MPU6050_ADDRESS, bytes((REG_CONFIG, 0x04)))
    i2c.writeto(MPU6050_ADDRESS, bytes((REG_ACCEL_CONFIG, 0x00)))
finally:
    i2c.unlock()


register = bytes((REG_ACCEL_XOUT_H,))
raw = bytearray(6)
last_identity = 0.0
was_connected = False
if usb_cdc.data is not None:
    usb_cdc.data.write_timeout = 0.2  # Do not hang forever when the PC disconnects.


def identity_packet():
    """Return an 11-byte WIT-framed DisplayRotate Pico identity packet."""
    packet = bytearray((0x55, 0x5A))
    packet.extend(b"DRPICO")
    packet.extend((0x01, 0x00))  # protocol version, capability flags
    packet.append(sum(packet) & 0xFF)
    return packet

while True:
    try:
        while not i2c.try_lock():
            pass
        try:
            i2c.writeto_then_readfrom(MPU6050_ADDRESS, register, raw)
        finally:
            i2c.unlock()

        # MPU-6050 +/-2 g is 16384 counts/g. WIT +/-16 g packets use
        # 2048 counts/g, so divide by eight to keep the PC-side filter valid.
        x, y, z = struct.unpack(">hhh", raw)
        x //= 8
        y //= 8
        z //= 8

        packet = bytearray((0x55, 0x51))
        packet.extend(struct.pack("<hhh", x, y, z))
        packet.extend((0x00, 0x00))
        packet.append(sum(packet) & 0xFF)

        if usb_cdc.data is not None and usb_cdc.data.connected:
            now = time.monotonic()
            if not was_connected or now - last_identity >= 1.0:
                usb_cdc.data.write(identity_packet())
                last_identity = now
            was_connected = True
            usb_cdc.data.write(packet)
        else:
            was_connected = False
        time.sleep(0.05)  # 20 Hz is ample for a one-second stable decision.
    except OSError:
        was_connected = False
        # A loose sensor wire must not stop the firmware permanently.
        time.sleep(0.5)
