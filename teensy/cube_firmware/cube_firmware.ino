// CubeProject — Teensy 4.0 firmware
// Drives 8 parallel strips of 512 PL9823 LEDs (4096 total) via OctoWS2811.
// Receives full frames from the PC app over USB serial.
//
// Protocol (PC → Teensy):
//   [0xAB][0xCD]  — 2-byte sync header
//   [R][G][B] × 4096  — 12,288 bytes of pixel data, LED 0 first
//   Total: 12,290 bytes per frame
//
// Protocol (Teensy → PC):
//   [0x01]  — ACK after each frame is latched to the strips
//   [0xFF]  — NAK if sync header was not recognised
//
// Wiring (OctoWS2811 Teensy 4.0 output pins):
//   Strip 0 → Pin 2   (LEDs 0–511)
//   Strip 1 → Pin 14  (LEDs 512–1023)
//   Strip 2 → Pin 7   (LEDs 1024–1535)
//   Strip 3 → Pin 8   (LEDs 1536–2047)
//   Strip 4 → Pin 6   (LEDs 2048–2559)
//   Strip 5 → Pin 20  (LEDs 2560–3071)
//   Strip 6 → Pin 21  (LEDs 3072–3583)
//   Strip 7 → Pin 5   (LEDs 3584–4095)
//
// IMPORTANT: Use a 74AHCT125 level shifter on each data line.
// Teensy 4.0 is 3.3V logic; PL9823 data input requires ~3.5V minimum.
// Without a level shifter you may get glitches, especially on longer strips.

#include <OctoWS2811.h>

// ── Configuration ────────────────────────────────────────────────────────────

static const int LEDS_PER_STRIP = 512;
static const int NUM_STRIPS     = 8;
static const int TOTAL_LEDS     = LEDS_PER_STRIP * NUM_STRIPS; // 4096

static const uint8_t SYNC_A = 0xAB;
static const uint8_t SYNC_B = 0xCD;
static const uint8_t ACK    = 0x01;
static const uint8_t NAK    = 0xFF;

// ── OctoWS2811 setup ─────────────────────────────────────────────────────────
// DMAMEM keeps the display buffer in non-cached RAM for DMA access.

DMAMEM int displayMemory[LEDS_PER_STRIP * 6]; // OctoWS2811 internal buffer
int      drawingMemory[LEDS_PER_STRIP  * 6];  // double-buffer

// PL9823 uses GRB byte order (same as WS2812).
// WS2811_GRB | WS2811_800kHz matches the PL9823 protocol.
OctoWS2811 leds(LEDS_PER_STRIP, displayMemory, drawingMemory,
                WS2811_GRB | WS2811_800kHz);

// ── Receive buffer ───────────────────────────────────────────────────────────
// 3 bytes per LED (R, G, B in the order sent from the PC app)

static uint8_t frameBuf[TOTAL_LEDS * 3];

// ── Setup ─────────────────────────────────────────────────────────────────────

void setup()
{
    leds.begin();
    leds.show(); // clear all LEDs on startup

    // USB serial — baud rate is ignored for native USB, but set something
    // recognisable so the PC side can open the port consistently.
    Serial.begin(115200);
}

// ── Main loop ─────────────────────────────────────────────────────────────────

void loop()
{
    // Wait for sync header
    if (Serial.available() < 2) return;

    uint8_t a = Serial.read();
    if (a != SYNC_A) { Serial.write(NAK); return; }

    uint8_t b = Serial.read();
    if (b != SYNC_B) { Serial.write(NAK); return; }

    // Read 12,288 bytes of pixel data
    int received = 0;
    while (received < (int)sizeof(frameBuf))
    {
        int chunk = Serial.readBytes((char*)(frameBuf + received),
                                     sizeof(frameBuf) - received);
        if (chunk <= 0) break; // timeout
        received += chunk;
    }

    if (received < (int)sizeof(frameBuf))
    {
        // Incomplete frame — discard and NAK
        Serial.write(NAK);
        return;
    }

    // Copy pixel data into OctoWS2811 buffer
    for (int i = 0; i < TOTAL_LEDS; i++)
    {
        uint8_t r = frameBuf[i * 3    ];
        uint8_t g = frameBuf[i * 3 + 1];
        uint8_t b = frameBuf[i * 3 + 2];
        // OctoWS2811 packs as a 24-bit int: 0x00RRGGBB
        leds.setPixel(i, (r << 16) | (g << 8) | b);
    }

    leds.show(); // latch to strips (non-blocking DMA)
    Serial.write(ACK);
}
