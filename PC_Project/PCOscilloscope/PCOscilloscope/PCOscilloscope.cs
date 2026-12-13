using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using ScottPlot.WinForms;

namespace PCOscilloscope
{
    /// <summary>
    /// PC Oscilloscope
    ///
    /// The FPGA streams one byte per ADC sample over the UART (8-bit, 0..3.3 V).
    /// A background thread reads the serial port and writes every sample into a
    /// circular "ring" buffer (and into a CSV file when logging is on).
    /// A UI timer runs every 40 ms, copies the newest samples out of the ring
    /// buffer, looks for a trigger point and draws one screen of data.
    /// </summary>
    public partial class PCOscilloscope : Form
    {
        // ------------------------------------------------------------------
        // Constants
        // ------------------------------------------------------------------
        private const double VRef = 3.3;                       // ADC reference voltage
        private const int AdcCodes = 256;                      // 8 bits per sample over the UART
        private const double VoltsPerCode = VRef / AdcCodes;   // 1 LSB in volts
        private const int HorizontalDivs = 10;                 // like a real scope: 10 x 8 grid
        private const int VerticalDivs = 8;
        private const int RingSize = 1 << 18;                  // 262,144 samples (~52 s at 5 kHz). Must be a power of 2.
        private const double TriggerHysteresisV = 0.03;        // ~2 LSB, stops noise causing false triggers

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Small helper so combo boxes can hold a number but show nice text
        private sealed record Option(double Value, string Text)
        {
            public override string ToString() => Text;
        }

        // ------------------------------------------------------------------
        // Acquisition - shared between the reader thread and the UI thread
        // ------------------------------------------------------------------
        private readonly double[] ring = new double[RingSize];  // newest samples, in volts
        private long totalSamples;                              // samples received since Connect
        private readonly object ringLock = new();

        private SerialPort? serialPort;
        private Thread? readThread;
        private volatile bool keepReading;
        private volatile string? readError;                     // set by the reader thread if the port fails

        // ------------------------------------------------------------------
        // CSV logging - shared between the reader thread and the UI thread
        // ------------------------------------------------------------------
        private StreamWriter? logWriter;
        private string logFileName = "";
        private long logStartSample = -1;                       // -1 = "set on the next batch"
        private long logSampleCount;
        private double logSampleRate;
        private volatile string? logError;
        private readonly object logLock = new();

        // ------------------------------------------------------------------
        // Display state - UI thread only
        // ------------------------------------------------------------------
        private bool running = true;
        private long lastTriggerSample = -1;                    // absolute index of the last trigger shown
        private readonly Stopwatch sinceTrigger = Stopwatch.StartNew();
        private string acqState = "Disconnected";
        private readonly double[] snap = new double[RingSize];  // copy of recent history, used for triggering
        private double[] dispX = Array.Empty<double>();         // time (ms) of each point on screen
        private double[] dispY = Array.Empty<double>();         // voltage of each point on screen
        private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 40 };

        // ------------------------------------------------------------------
        // Plot and its plottables
        // ------------------------------------------------------------------
        private readonly FormsPlot myPlot = new() { Dock = DockStyle.Fill };
        private ScottPlot.Plottables.SignalXY? trace;
        private ScottPlot.Plottables.HorizontalLine? trigLevelLine;
        private ScottPlot.Plottables.VerticalLine? trigTimeLine;

        // ------------------------------------------------------------------
        // Controls
        // ------------------------------------------------------------------
        private readonly ComboBox cmbPort = NewCombo();
        private readonly ComboBox cmbBaud = NewCombo("115200", "230400", "460800", "921600", "1000000");
        private readonly Button btnRefreshPorts = new() { Text = "Refresh", AutoSize = true };
        private readonly Button btnConnect = new() { Text = "Connect", AutoSize = true };
        private readonly NumericUpDown numSampleRate = new() { Minimum = 100, Maximum = 1_000_000, Value = 5000, Increment = 100, ThousandsSeparator = true };

        private readonly ComboBox cmbTimeDiv = NewCombo(
            new Option(1, "1 ms/div"), new Option(2, "2 ms/div"), new Option(5, "5 ms/div"),
            new Option(10, "10 ms/div"), new Option(20, "20 ms/div"), new Option(50, "50 ms/div"),
            new Option(100, "100 ms/div"), new Option(200, "200 ms/div"), new Option(500, "500 ms/div"));

        private readonly ComboBox cmbVoltDiv = NewCombo(
            new Option(0.05, "50 mV/div"), new Option(0.1, "100 mV/div"), new Option(0.2, "200 mV/div"),
            new Option(0.5, "500 mV/div"), new Option(1.0, "1 V/div"));
        private readonly NumericUpDown numOffset = new() { Minimum = -5, Maximum = 5, DecimalPlaces = 2, Increment = 0.05M, Value = 1.65M };

        private readonly ComboBox cmbTrigMode = NewCombo("Auto", "Normal", "Single", "Roll");
        private readonly ComboBox cmbTrigEdge = NewCombo("Rising", "Falling");
        private readonly NumericUpDown numTrigLevel = new() { Minimum = 0, Maximum = 3.3M, DecimalPlaces = 2, Increment = 0.05M, Value = 1.65M };
        private readonly NumericUpDown numTrigPos = new() { Minimum = 0, Maximum = 100, Increment = 10, Value = 50 };

        private readonly Button btnRunStop = new() { Text = "Stop", AutoSize = true };
        private readonly Button btnSingle = new() { Text = "Single", AutoSize = true };

        private readonly Label lblMeas = new() { AutoSize = true, Font = new Font("Consolas", 9.5f) };

        private readonly Button btnLog = new() { Text = "Start logging...", AutoSize = true, Enabled = false };
        private readonly Button btnSaveScreen = new() { Text = "Save screen...", AutoSize = true };
        private readonly Label lblLog = new() { AutoSize = true, Text = "Not logging", MaximumSize = new Size(215, 0) };

        private readonly ToolStripStatusLabel statusLabel = new() { Text = "Disconnected" };

        // ==================================================================
        // Construction
        // ==================================================================
        public PCOscilloscope()
        {
            InitializeComponent();
            BuildUi();
            SetupPlot();
            RefreshPortList();
            ApplyAxes();

            refreshTimer.Tick += OnRefreshTick;
            refreshTimer.Start();

            FormClosing += OnClosing;
        }

        private void BuildUi()
        {
            Text = "PC Oscilloscope";
            ClientSize = new Size(1150, 640);
            MinimumSize = new Size(900, 600);

            // Right-hand control panel
            var side = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 250,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(4)
            };

            // --- Connection ---
            var conn = NewGrid();
            AddRow(conn, "Port", cmbPort);
            AddRow(conn, "Baud", cmbBaud);
            AddRow(conn, "Sample rate (Hz)", numSampleRate);
            AddSpan(conn, ButtonRow(btnRefreshPorts, btnConnect));
            side.Controls.Add(Group("Connection", conn));

            // --- Horizontal / Vertical ---
            var scales = NewGrid();
            AddRow(scales, "Timebase", cmbTimeDiv);
            AddRow(scales, "Volts", cmbVoltDiv);
            AddRow(scales, "Offset (V)", numOffset);
            side.Controls.Add(Group("Horizontal / Vertical", scales));
            cmbTimeDiv.SelectedIndex = 4;   // 20 ms/div  -> 200 ms on screen
            cmbVoltDiv.SelectedIndex = 3;   // 500 mV/div -> 4 V on screen

            // --- Trigger ---
            var trig = NewGrid();
            AddRow(trig, "Mode", cmbTrigMode);
            AddRow(trig, "Edge", cmbTrigEdge);
            AddRow(trig, "Level (V)", numTrigLevel);
            AddRow(trig, "Position (%)", numTrigPos);
            AddSpan(trig, ButtonRow(btnRunStop, btnSingle));
            side.Controls.Add(Group("Trigger", trig));

            // --- Measurements ---
            var meas = NewGrid();
            AddSpan(meas, lblMeas);
            side.Controls.Add(Group("Measurements", meas));

            // --- Logging ---
            var log = NewGrid();
            AddSpan(log, ButtonRow(btnLog, btnSaveScreen));
            AddSpan(log, lblLog);
            side.Controls.Add(Group("Data logging (CSV)", log));

            var status = new StatusStrip();
            status.Items.Add(statusLabel);

            Controls.Add(myPlot);
            Controls.Add(side);
            Controls.Add(status);
            myPlot.BringToFront();          // make the plot fill whatever space is left

            // --- Events ---
            btnRefreshPorts.Click += (s, e) => RefreshPortList();
            btnConnect.Click += (s, e) => { if (serialPort == null) Connect(); else Disconnect(); };
            btnRunStop.Click += (s, e) => SetRunning(!running);
            btnSingle.Click += (s, e) => ArmSingle();
            btnLog.Click += (s, e) => { if (IsLogging()) StopLogging(); else StartLogging(); };
            btnSaveScreen.Click += (s, e) => SaveScreen();

            cmbTimeDiv.SelectedIndexChanged += (s, e) => ApplyAxes();
            cmbVoltDiv.SelectedIndexChanged += (s, e) => ApplyAxes();
            numOffset.ValueChanged += (s, e) => ApplyAxes();
            numTrigLevel.ValueChanged += (s, e) => ApplyAxes();
            numTrigPos.ValueChanged += (s, e) => ApplyAxes();
            cmbTrigMode.SelectedIndexChanged += (s, e) => { if (TriggerMode == "Single") ArmSingle(); ApplyAxes(); };

            UpdateMeasurements(0);
            SetRunning(true);
        }

        private void SetupPlot()
        {
            var plot = myPlot.Plot;

            // Scope-style dark theme
            plot.FigureBackground.Color = ScottPlot.Color.FromHex("#1E1E1E");
            plot.DataBackground.Color = ScottPlot.Color.FromHex("#101010");
            plot.Axes.Color(ScottPlot.Color.FromHex("#D0D0D0"));
            plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#3A3A3A");

            plot.XLabel("Time (ms)");
            plot.YLabel("Voltage (V)");

            trigLevelLine = plot.Add.HorizontalLine(1.65);
            trigLevelLine.Color = ScottPlot.Colors.Orange;
            trigLevelLine.LinePattern = ScottPlot.LinePattern.Dashed;
            trigLevelLine.LineWidth = 1;

            trigTimeLine = plot.Add.VerticalLine(0);
            trigTimeLine.Color = ScottPlot.Colors.Orange;
            trigTimeLine.LinePattern = ScottPlot.LinePattern.Dotted;
            trigTimeLine.LineWidth = 1;

            // The scales are set by the controls, so turn off mouse pan/zoom
            myPlot.UserInputProcessor.Disable();
        }

        // ==================================================================
        // Serial port connection
        // ==================================================================
        private void RefreshPortList()
        {
            string? previous = cmbPort.SelectedItem as string;
            string[] ports = SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToArray();

            cmbPort.Items.Clear();
            cmbPort.Items.AddRange(ports);

            if (previous != null && ports.Contains(previous))
                cmbPort.SelectedItem = previous;
            else if (ports.Length > 0)
                cmbPort.SelectedIndex = ports.Length - 1;   // USB-serial ports usually have the highest number
        }

        private void Connect()
        {
            if (cmbPort.SelectedItem is not string portName)
            {
                MessageBox.Show(this, "No serial port selected.", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var port = new SerialPort(portName, int.Parse(cmbBaud.Text, Inv))
            {
                ReadTimeout = 100,              // Read() returns at least every 100 ms so the thread can stop
                ReadBufferSize = 1 << 16
            };

            try
            {
                port.Open();
                port.DiscardInBuffer();
            }
            catch (Exception ex)
            {
                port.Dispose();
                MessageBox.Show(this, $"Could not open {portName}:\n{ex.Message}", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            serialPort = port;
            lock (ringLock) totalSamples = 0;
            lastTriggerSample = -1;
            sinceTrigger.Restart();

            keepReading = true;
            readError = null;
            readThread = new Thread(() => ReadSerialData(port)) { IsBackground = true, Name = "Serial reader" };
            readThread.Start();

            UpdateConnectionUi();
        }

        private void Disconnect()
        {
            StopLogging();

            keepReading = false;
            readThread?.Join(500);              // Read() times out after 100 ms, so this is quick
            readThread = null;

            try { serialPort?.Close(); } catch { /* port may already be gone (USB unplugged) */ }
            serialPort?.Dispose();
            serialPort = null;

            acqState = "Disconnected";
            UpdateConnectionUi();
        }

        private void UpdateConnectionUi()
        {
            bool connected = serialPort != null;
            btnConnect.Text = connected ? "Disconnect" : "Connect";
            cmbPort.Enabled = !connected;
            cmbBaud.Enabled = !connected;
            btnRefreshPorts.Enabled = !connected;
            btnLog.Enabled = connected;
        }

        // ==================================================================
        // Reader thread: serial port -> ring buffer (+ CSV file)
        // ==================================================================
        private void ReadSerialData(SerialPort port)
        {
            byte[] rx = new byte[4096];
            var csv = new StringBuilder();

            while (keepReading)
            {
                int n;
                try
                {
                    n = port.Read(rx, 0, rx.Length);   // blocks until data arrives or 100 ms passes
                }
                catch (TimeoutException)
                {
                    continue;
                }
                catch (Exception ex)
                {
                    if (keepReading) readError = ex.Message;   // e.g. USB cable unplugged
                    break;
                }

                // 1) Store the samples in the ring buffer
                long firstIndex;
                lock (ringLock)
                {
                    firstIndex = totalSamples;
                    for (int i = 0; i < n; i++)
                        ring[(int)((firstIndex + i) & (RingSize - 1))] = rx[i] * VoltsPerCode;
                    totalSamples += n;
                }

                // 2) Append them to the CSV file if logging
                lock (logLock)
                {
                    if (logWriter == null) continue;

                    if (logStartSample < 0) logStartSample = firstIndex;   // first batch after Start: time = 0

                    csv.Clear();
                    for (int i = 0; i < n; i++)
                    {
                        long sample = firstIndex + i - logStartSample;
                        double time = sample / logSampleRate;
                        csv.Append(sample.ToString(Inv)).Append(',')
                           .Append(time.ToString("F6", Inv)).Append(',')
                           .Append(rx[i].ToString(Inv)).Append(',')
                           .Append((rx[i] * VoltsPerCode).ToString("F4", Inv)).Append('\n');
                    }

                    try
                    {
                        logWriter.Write(csv);
                        logSampleCount += n;
                    }
                    catch (Exception ex)
                    {
                        logError = ex.Message;          // e.g. disk full
                        logWriter.Dispose();
                        logWriter = null;
                    }
                }
            }
        }

        // ==================================================================
        // UI timer: trigger + draw
        // ==================================================================
        private void OnRefreshTick(object? sender, EventArgs e)
        {
            HandleBackgroundErrors();

            if (running && serialPort != null)
                AcquireFrame();

            UpdateStatus();
        }

        private string TriggerMode => cmbTrigMode.Text;
        private int SampleRate => (int)numSampleRate.Value;
        private double MsPerDiv => ((Option)cmbTimeDiv.SelectedItem!).Value;
        private double VoltsPerDiv => ((Option)cmbVoltDiv.SelectedItem!).Value;

        /// <summary>Where the trigger point sits on screen, 0 (left) to 1 (right).</summary>
        private double TriggerFraction => TriggerMode == "Roll" ? 1.0 : (double)numTrigPos.Value / 100.0;

        private void AcquireFrame()
        {
            int fs = SampleRate;
            int n = Math.Clamp((int)Math.Round(MsPerDiv * HorizontalDivs * fs / 1000.0), 2, RingSize / 4);
            int pre = (int)Math.Round((n - 1) * TriggerFraction);   // samples before the trigger point
            int post = n - 1 - pre;                                 // samples after it

            // Copy the newest history out of the ring buffer (enough for a trigger search)
            long end;
            int count;
            lock (ringLock)
            {
                end = totalSamples;
                count = (int)Math.Min(Math.Min(end, RingSize), 3L * n + fs / 2);

                int start = (int)((end - count) & (RingSize - 1));
                int firstPart = Math.Min(count, RingSize - start);
                Array.Copy(ring, start, snap, 0, firstPart);
                Array.Copy(ring, 0, snap, firstPart, count - firstPart);
            }

            if (count < n)
            {
                acqState = "Filling buffer...";
                return;
            }

            long snapStart = end - count;   // absolute sample number of snap[0]
            int frameStart;                 // index in snap[] of the first sample on screen

            if (TriggerMode == "Roll")
            {
                frameStart = count - n;
                acqState = "Roll";
            }
            else
            {
                int t = FindTrigger(count, pre, post, snapStart);
                if (t >= 0)
                {
                    lastTriggerSample = snapStart + t;
                    sinceTrigger.Restart();
                    frameStart = t - pre;
                    acqState = "Triggered";
                    if (TriggerMode == "Single") SetRunning(false);
                }
                else if (TriggerMode == "Auto" && sinceTrigger.ElapsedMilliseconds > Math.Max(200, 2 * MsPerDiv * HorizontalDivs))
                {
                    frameStart = count - n;   // no trigger for a while: free-run so something is visible
                    acqState = "Auto (no trigger)";
                }
                else
                {
                    acqState = TriggerMode == "Single" ? "Armed" : "Waiting for trigger";
                    return;                   // keep the last trace on screen
                }
            }

            ShowFrame(frameStart, n, pre, fs);
        }

        /// <summary>
        /// Finds the most recent trigger crossing in snap[] that has enough data either side of it
        /// and has not been shown before. Returns its index in snap[] or -1.
        /// Hysteresis: the signal must first go below (level - hyst) before a rising crossing
        /// counts, so noise sitting on the level does not trigger repeatedly.
        /// </summary>
        private int FindTrigger(int count, int pre, int post, long snapStart)
        {
            double level = (double)numTrigLevel.Value;
            bool rising = cmbTrigEdge.SelectedIndex == 0;
            bool armed = false;
            int found = -1;
            int last = count - 1 - post;

            for (int i = 0; i <= last; i++)
            {
                double v = snap[i];
                bool crossed;

                if (rising)
                {
                    if (v < level - TriggerHysteresisV) { armed = true; continue; }
                    crossed = armed && v >= level;
                }
                else
                {
                    if (v > level + TriggerHysteresisV) { armed = true; continue; }
                    crossed = armed && v <= level;
                }

                if (crossed)
                {
                    armed = false;
                    if (i >= pre && snapStart + i > lastTriggerSample)
                        found = i;
                }
            }
            return found;
        }

        private void ShowFrame(int frameStart, int n, int pre, int fs)
        {
            // (Re)create the trace when the number of points on screen changes
            if (dispY.Length != n)
            {
                dispX = new double[n];
                dispY = new double[n];
                if (trace != null) myPlot.Plot.Remove(trace);
                trace = myPlot.Plot.Add.SignalXY(dispX, dispY);
                trace.Color = ScottPlot.Colors.Yellow;
                trace.LineWidth = 1.5f;
            }

            double dtMs = 1000.0 / fs;
            for (int i = 0; i < n; i++)
            {
                dispX[i] = (i - pre) * dtMs;          // time relative to the trigger point
                dispY[i] = snap[frameStart + i];
            }

            UpdateMeasurements(fs);
            ApplyAxes();
        }

        /// <summary>Sets axis limits, grid spacing and trigger markers from the controls, then redraws.</summary>
        private void ApplyAxes()
        {
            if (cmbTimeDiv.SelectedItem == null || cmbVoltDiv.SelectedItem == null) return;

            double width = MsPerDiv * HorizontalDivs;
            double xMin = -TriggerFraction * width;
            double height = VoltsPerDiv * VerticalDivs;
            double yMin = (double)numOffset.Value - height / 2;

            var plot = myPlot.Plot;
            plot.Axes.SetLimits(xMin, xMin + width, yMin, yMin + height);
            plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericFixedInterval(MsPerDiv);
            plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericFixedInterval(VoltsPerDiv);

            bool showTrigger = TriggerMode != "Roll";
            if (trigLevelLine != null)
            {
                trigLevelLine.Y = (double)numTrigLevel.Value;
                trigLevelLine.IsVisible = showTrigger;
            }
            if (trigTimeLine != null)
                trigTimeLine.IsVisible = showTrigger;

            myPlot.Refresh();
        }

        // ==================================================================
        // Run / Stop / Single
        // ==================================================================
        private void SetRunning(bool run)
        {
            running = run;
            btnRunStop.Text = run ? "Stop" : "Run";
            btnRunStop.BackColor = run ? Color.FromArgb(120, 200, 120) : Color.FromArgb(220, 110, 110);
            if (!run) acqState = "Stopped";
            else if (TriggerMode == "Single") ArmSingle();
        }

        private void ArmSingle()
        {
            if (TriggerMode != "Single") cmbTrigMode.SelectedItem = "Single";   // this calls back into ArmSingle
            lock (ringLock) lastTriggerSample = totalSamples;                  // only accept a new trigger
            running = true;
            btnRunStop.Text = "Stop";
            btnRunStop.BackColor = Color.FromArgb(120, 200, 120);
            acqState = "Armed";
        }

        // ==================================================================
        // Measurements
        // ==================================================================
        private void UpdateMeasurements(int fs)
        {
            if (dispY.Length < 2 || fs <= 0)
            {
                lblMeas.Text = "Vmax   ---\nVmin   ---\nVpp    ---\nVavg   ---\nVrms   ---\nFreq   ---";
                return;
            }

            double max = double.MinValue, min = double.MaxValue, sum = 0, sumSq = 0;
            foreach (double v in dispY)
            {
                if (v > max) max = v;
                if (v < min) min = v;
                sum += v;
                sumSq += v * v;
            }
            double avg = sum / dispY.Length;
            double rms = Math.Sqrt(sumSq / dispY.Length);
            double pp = max - min;

            // Frequency: average spacing of rising crossings of the mid level
            string freqText = "---";
            if (pp > 3 * VoltsPerCode)
            {
                double mid = (max + min) / 2;
                double hyst = Math.Max(0.1 * pp, TriggerHysteresisV);
                bool armed = false;
                int first = -1, last = -1, crossings = 0;

                for (int i = 0; i < dispY.Length; i++)
                {
                    if (dispY[i] < mid - hyst) armed = true;
                    else if (armed && dispY[i] >= mid)
                    {
                        armed = false;
                        if (first < 0) first = i;
                        last = i;
                        crossings++;
                    }
                }

                if (crossings >= 2)
                {
                    double periodS = (last - first) / (double)(crossings - 1) / fs;
                    freqText = FormatFrequency(1.0 / periodS);
                }
            }

            lblMeas.Text =
                $"Vmax   {max,7:F3} V\n" +
                $"Vmin   {min,7:F3} V\n" +
                $"Vpp    {pp,7:F3} V\n" +
                $"Vavg   {avg,7:F3} V\n" +
                $"Vrms   {rms,7:F3} V\n" +
                $"Freq   {freqText}";
        }

        private static string FormatFrequency(double hz) =>
            hz >= 1000 ? $"{hz / 1000,7:F3} kHz" : $"{hz,7:F2} Hz";

        // ==================================================================
        // CSV logging
        // ==================================================================
        private bool IsLogging()
        {
            lock (logLock) return logWriter != null;
        }

        private void StartLogging()
        {
            using var dlg = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"scope_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            StreamWriter writer;
            try
            {
                writer = new StreamWriter(dlg.FileName, false, new UTF8Encoding(false), 1 << 16);
                writer.WriteLine("Sample,Time_s,ADC_Code,Voltage_V");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not create the log file:\n{ex.Message}", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            lock (logLock)
            {
                logWriter = writer;
                logFileName = Path.GetFileName(dlg.FileName);
                logStartSample = -1;               // the reader thread sets this on its next batch
                logSampleCount = 0;
                logSampleRate = SampleRate;
            }

            btnLog.Text = "Stop logging";
            numSampleRate.Enabled = false;          // the time column depends on it
        }

        private void StopLogging()
        {
            lock (logLock)
            {
                if (logWriter != null)
                {
                    try { logWriter.Flush(); } catch { /* reported below if it matters */ }
                    logWriter.Dispose();
                    logWriter = null;
                }
            }
            btnLog.Text = "Start logging...";
            numSampleRate.Enabled = true;
        }

        /// <summary>Saves just the waveform currently on screen.</summary>
        private void SaveScreen()
        {
            if (dispY.Length == 0)
            {
                MessageBox.Show(this, "There is no waveform on screen yet.", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var dlg = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"screen_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                using var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(false));
                w.WriteLine("Time_ms,Voltage_V");
                for (int i = 0; i < dispY.Length; i++)
                    w.WriteLine($"{dispX[i].ToString("F4", Inv)},{dispY[i].ToString("F4", Inv)}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not save the file:\n{ex.Message}", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ==================================================================
        // Status and error reporting
        // ==================================================================
        private void HandleBackgroundErrors()
        {
            string? err = readError;
            if (err != null)
            {
                readError = null;
                Disconnect();
                MessageBox.Show(this, $"Serial port error - disconnected.\n{err}", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            string? logErr = logError;
            if (logErr != null)
            {
                logError = null;
                StopLogging();
                MessageBox.Show(this, $"Logging stopped.\n{logErr}", "PC Oscilloscope", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateStatus()
        {
            long samples;
            lock (ringLock) samples = totalSamples;

            statusLabel.Text = serialPort == null
                ? "Disconnected"
                : $"{serialPort.PortName} @ {serialPort.BaudRate} baud  |  {samples:N0} samples received  |  {acqState}";

            lock (logLock)
            {
                if (logWriter != null)
                {
                    double seconds = logSampleCount / logSampleRate;
                    lblLog.Text = $"Logging to {logFileName}\n{logSampleCount:N0} samples ({seconds:F1} s)";
                }
                else
                {
                    lblLog.Text = logFileName.Length > 0 ? $"Last log saved: {logFileName}" : "Not logging";
                }
            }
        }

        private void OnClosing(object? sender, FormClosingEventArgs e)
        {
            refreshTimer.Stop();
            Disconnect();   // also closes the log file
        }

        // ==================================================================
        // Small layout helpers
        // ==================================================================
        private static ComboBox NewCombo(params object[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            c.Items.AddRange(items);
            if (items.Length > 0) c.SelectedIndex = 0;
            return c;
        }

        private static TableLayoutPanel NewGrid()
        {
            var g = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return g;
        }

        private static void AddRow(TableLayoutPanel g, string label, Control c)
        {
            c.Dock = DockStyle.Fill;
            g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
            g.Controls.Add(c);
        }

        private static void AddSpan(TableLayoutPanel g, Control c)
        {
            g.Controls.Add(c);
            g.SetColumnSpan(c, 2);
        }

        private static FlowLayoutPanel ButtonRow(params Control[] buttons)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row.Controls.AddRange(buttons);
            return row;
        }

        private static GroupBox Group(string title, Control content)
        {
            var gb = new GroupBox
            {
                Text = title,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(228, 0),
                Padding = new Padding(6)
            };
            gb.Controls.Add(content);
            return gb;
        }
    }
}