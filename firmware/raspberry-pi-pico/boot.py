"""Enable a separate USB serial data port for DisplayRotate.

Copy this file to the root of the CIRCUITPY drive, then reconnect the Pico.
"""

import usb_cdc
import usb_hid

usb_hid.disable()  # Sensor adapter only: never enumerate as a keyboard or mouse.
usb_cdc.enable(console=True, data=True)
