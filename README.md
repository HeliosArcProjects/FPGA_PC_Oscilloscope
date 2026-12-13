# PC Oscilloscope

A simple PC-based oscilloscope built from an FPGA and a Windows app.
The FPGA reads an SPI ADC, sends the samples to the PC over a UART, and a C# WinForms app shows them as a live, triggered waveform. You can also log the data to CSV.

<!-- TODO: add a screenshot of the app, e.g. docs/screenshot.png -->
![[PC Oscilloscope screenshot](docs/screenshot.png](https://github.com/HeliosArcProjects/FPGA_PC_Oscilloscope/blob/main/screenshot.png))

---

## Features

**FPGA (VHDL)**
- SPI ADC interface (10-bit ADC, 25 MHz SCLK)
- Fixed 5 kHz output sample rate, set from the 25 MHz system clock
- UART transmitter, 115200 baud, 8N1
- Small, readable, vendor-neutral VHDL: no IP cores

**PC app (C# / .NET, WinForms + ScottPlot)**
- COM port selection with connect and disconnect
- Timebase (1–500 ms/div), volts/div and vertical offset
- Trigger modes **Auto**, **Normal**, **Single** and **Roll**, with rising or falling edge, level and position
- Run / Stop / Single buttons
- Live measurements: Vmax, Vmin, Vpp, Vavg, Vrms, frequency
- **CSV logging** of every sample to disk, plus "Save screen" to export the current trace

---

## How it works

```mermaid
flowchart LR
    SIG([Input signal]) --> ADC[SPI ADC]
    subgraph FPGA
        A[ADC.vhd<br/>SPI capture] --> S[Sample tick<br/>5 kHz]
        S --> U[UART_Transmitter.vhd<br/>115200 8N1]
    end
    ADC -- SDO --> A
    A -- SCLK / CSn --> ADC
    U -- TX --> USB[USB-UART bridge]
    USB --> PC[PC app<br/>PCOscilloscope]
```

1. `ADC.vhd` runs the ADC continuously and produces a new 10-bit result every 16 clocks.
2. `Oscilloscope.vhd` produces a tick every 5000 clocks (200 µs → **5 kHz**). On each tick it sends the latest ADC result.
3. `UART_Transmitter.vhd` sends the top 8 bits of that result as one UART byte.
4. On the PC, a background thread reads the bytes into a ring buffer (about 52 s of history at 5 kHz). A 40 ms UI timer looks for a trigger point and draws one screen of data.

---

## Serial protocol

The protocol is the link between the two halves. **If you change it on one side, change it on the other.**

| Parameter       | Value                                   |
|-----------------|-----------------------------------------|
| Baud rate       | 115200, 8 data bits, no parity, 1 stop  |
| Sample rate     | 5000 samples/s (one byte every 200 µs)  |
| Sample format   | 1 byte per sample, unsigned, `ADC[9:2]` |
| Scaling         | `V = code × 3.3 / 256`                  |
| Framing         | None needed: every byte is one sample   |

Bandwidth: 5000 bytes/s is about 43% of what 115200 baud can carry.

---

## Repository layout

```
PC-Oscilloscope/
├── README.md
├── fpga/
│   ├── src/
│   │   ├── Oscilloscope.vhd       top level: sample tick, ADC → UART
│   │   ├── ADC.vhd                SPI ADC capture
│   │   └── UART_Transmitter.vhd   8N1 UART transmitter
│   └── constraints/               pin assignments
├── pc-app/
│   └── PCOscilloscope/            C# WinForms project
│       ├── PCOscilloscope.csproj
│       ├── PCOscilloscope.cs      main form: UI, triggering, logging
│       ├── PCOscilloscope.Designer.cs
│       └── Program.cs
└── docs/                          screenshots, diagrams
```

---

## Hardware

| Item            | Details |
|-----------------|---------|
| FPGA board      | FPGA Explorer board <!-- TODO: link to the board --> |
| FPGA device     | <!-- TODO: FPGA part number --> |
| ADC             | <!-- TODO: ADC part number --> 10-bit, SPI, 0–3.3 V input range |
| PC link         | USB-UART bridge on the board <!-- TODO: chip, e.g. FT232 / CP2102 --> |
| Clock           | 25 MHz |
| Reset           | SW2 (active low) |

> ⚠️ The ADC input range is 0–3.3 V. Do not connect signals outside this range without a suitable front end (attenuator, offset and protection).

### Pinout

<!-- TODO: fill in from your constraints file -->
| Signal      | Direction | FPGA pin | Description            |
|-------------|-----------|----------|------------------------|
| `clk_25MHz` | in        |          | 25 MHz oscillator      |
| `rst_n`     | in        |          | Reset button (SW2)     |
| `uart_tx`   | out       |          | To USB-UART RX         |
| `SPI_SCLK`  | out       |          | ADC serial clock       |
| `ADC_CSn`   | out       |          | ADC chip select        |
| `ADC_SDO`   | in        |          | ADC serial data out    |

---

## Getting started

### 1. Build and program the FPGA

<!-- TODO: name your toolchain, e.g. Lattice Radiant / Diamond, Gowin EDA, Vivado, Quartus -->
1. Create a project in your FPGA toolchain for the board's device.
2. Add the three files from `fpga/src/` and set `Oscilloscope` as the top level.
3. Add the pin constraints from `fpga/constraints/`.
4. Synthesise, place and route, then program the board.

A prebuilt bitstream is available on the [Releases](../../releases) page. <!-- TODO: remove this line if you don't publish one -->

### 2. Build and run the PC app

Requirements:
- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (or Visual Studio with the .NET desktop workload)
- NuGet packages (restored automatically): `ScottPlot.WinForms` 5.x, `System.IO.Ports`

From the command line:

```bash
cd pc-app/PCOscilloscope
dotnet run
```

Or open the project in Visual Studio and press **F5**.

### 3. Use it

1. Plug in the board and select its COM port (press **Refresh** if it isn't listed).
2. Leave the baud rate at **115200** and the sample rate at **5000 Hz**, then click **Connect**.
3. Feed a signal into the ADC input. A 50–500 Hz signal between 0 and 3.3 V is a good first test.
4. Set **Timebase** and **Volts**, then set the trigger **Level** to about the middle of the signal.

---

## Controls

| Group        | Control        | What it does |
|--------------|----------------|--------------|
| Connection   | Port / Baud    | Serial port settings |
|              | Sample rate    | Must match the FPGA (5000 Hz). Sets the time axis and the CSV time column |
| Horizontal   | Timebase       | ms per division (10 divisions across) |
| Vertical     | Volts          | V per division (8 divisions high) |
|              | Offset         | Voltage at the centre of the screen |
| Trigger      | Mode           | **Auto**: shows the trace even with no trigger. **Normal**: updates only on a trigger. **Single**: one capture, then stops. **Roll**: continuous scrolling, no trigger |
|              | Edge / Level   | Trigger on a rising or falling crossing of this voltage |
|              | Position       | Where the trigger point sits on screen (0% = left edge, 50% = centre) |
|              | Run/Stop, Single | Freeze the display, or arm a single capture |

---

## CSV logging

**Start logging…** writes every received sample to a file until you press **Stop logging**:

```csv
Sample,Time_s,ADC_Code,Voltage_V
0,0.000000,128,1.6500
1,0.000200,131,1.6887
2,0.000400,135,1.7402
```

- `Time_s` starts at 0 when logging starts and is calculated from the sample rate.
- The files use a `.` decimal separator, whatever the PC's region settings, so they open in Excel, Python (`pandas.read_csv`) and MATLAB.
- At 5 kHz a log grows by about 1.1 MB per minute.

**Save screen…** exports only the waveform currently displayed, as `Time_ms,Voltage_V`, with time measured from the trigger point.

---

## Changing the sample rate or baud rate

The sample rate is set by a counter in `Oscilloscope.vhd`:

```
divide value = 25 000 000 / sample_rate − 1     (5 kHz → 4999 = x"1387")
```

The baud rate is set by the bit timer in `UART_Transmitter.vhd`:

```
divide value = 25 000 000 / baud − 1            (115200 → 216 = x"D8")
```

Keep `sample_rate` below `baud / 10`, or the UART can't keep up. Then set the same sample rate and baud rate in the PC app.

---

## Limitations and ideas

- Only 8 of the ADC's 10 bits are sent. Sending all 10 needs 2 bytes per sample and a higher baud rate.
- The FPGA takes every 312th ADC result with no averaging, so signals above 2.5 kHz alias. Averaging (decimation) in the FPGA would help.
- There is no analogue front end, so the input range is fixed at 0–3.3 V.
- Ideas: on-screen cursors, FFT view, sample rate set from the PC, an Ethernet or USB link for higher speed.

---

## License

<!-- TODO: choose a license, e.g. MIT -->
This project is licensed under the MIT License. See [LICENSE](LICENSE).
