--------------------------------------------------------------------------------
-- File        : Oscilloscope.vhd
-- Description : Top level of the PC Oscilloscope FPGA design.
--
-- Overview
-- --------
-- This design turns the FPGA board into the "front end" of a simple PC
-- oscilloscope:
--
--      +---------+   SPI    +-----------+  ADCDout  +------------------+
--      |   ADC   |--------->|  ADC.vhd  |---------->| UART_Transmitter |---> uart_tx
--      |  (chip) |<---------|           | (10 bits) |    (8 bits)      |     (to PC)
--      +---------+          +-----------+           +------------------+
--                                                            ^
--                           SetSubSamplingFrequency ---------+
--                           (UARTTxStart, 5 kHz pulse)
--
--  1. The ADC block reads the external SPI ADC continuously. A new 10-bit
--     result is available every 16 clock cycles (25 MHz / 16 = 1.5625 MHz).
--  2. The SetSubSamplingFrequency process produces a one-clock pulse
--     (UARTTxStart) every 5000 clock cycles, i.e. at 5 kHz.
--  3. On each pulse, the UART transmitter sends the most recent ADC result to
--     the PC as one byte. Only the top 8 bits of the 10-bit result are sent
--     (ADCDout(9 downto 2)), so each sample fits in a single UART byte.
--
-- So the PC receives a stream of 8-bit samples at 5000 samples per second.
-- The PC app converts each byte to volts with:  V = byte * 3.3 / 256
--
-- Clock : 25 MHz (clk_25MHz)
-- Reset : rst_n, active low, from push button SW2 on the FPGA Explorer board.
--         It is inverted here to give the active-high reset (rst) that the
--         sub-blocks use. The reset is applied asynchronously in every block.
--------------------------------------------------------------------------------

library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;

entity Oscilloscope is
port
(
    clk_25MHz       : in std_logic;     -- 25 MHz system clock
    rst_n           : in std_logic;     -- Active-low reset (push button SW2)

    ----------
    -- UART --
    ----------
    uart_tx         : out std_logic;    -- Serial data to the PC (via the USB-UART bridge)


    -------------
    -- ADC SPI --
    -------------
    SPI_SCLK        : out std_logic;    -- SPI clock to the ADC
    ADC_SDO         : in std_logic;     -- Serial data from the ADC
    ADC_CSn         : out std_logic     -- Active-low chip select to the ADC
);
end entity;

architecture rtl of Oscilloscope is

    signal rst                  : std_logic;                    -- Active-high reset for the sub-blocks

    signal ADCDoutValid         : std_logic;                    -- Pulses high for one clock when ADCDout is updated (not used in this design)
    signal UARTTxStart          : std_logic;                    -- One-clock pulse at 5 kHz: "send a sample now"
    signal SamplePeriod         : unsigned(15 downto 0);        -- Counts clock cycles between samples sent to the PC
    signal ADCDout              : std_logic_vector(9 downto 0); -- Latest 10-bit ADC result

begin

    -- Invert the active-low push-button reset to get an active-high reset.
    rst <= not(rst_n);


    ----------------------------------------------------------------------------
    -- SetSubSamplingFrequency
    --
    -- Sets the rate at which samples are sent to the PC (the sample rate the
    -- PC sees).
    --
    -- SamplePeriod counts from 0 up to x"1387" (4999) and then back to 0, so
    -- one full count takes 5000 clock cycles:
    --
    --      25 MHz / 5000 = 5 kHz   (one sample every 200 us)
    --
    -- When the count wraps, UARTTxStart is driven high for exactly one clock
    -- cycle, which tells the UART transmitter to send the current ADC value.
    -- At all other times UARTTxStart is low.
    --
    -- To change the sample rate, change the compare value:
    --      compare value = (25 MHz / sample rate) - 1
    -- The sample rate must stay below (baud rate / 10), because each UART
    -- byte takes 10 bit periods to send (11,520 bytes/s max at 115200 baud).
    ----------------------------------------------------------------------------
    SetSubSamplingFrequency:process(rst, clk_25MHz)
    begin
        if rst = '1' then
            SamplePeriod <= (others => '0');
            UARTTxStart <= '0';
        elsif rising_edge(clk_25MHz) then

            if SamplePeriod = x"1387" then      -- x"1387" = 4999: end of the 200 us sample period
                SamplePeriod <= (others => '0');
                UARTTxStart <= '1';             -- Send a sample (high for this one clock only)
            else
                SamplePeriod <= SamplePeriod + 1;
                UARTTxStart <= '0';
            end if;

        end if;
    end process;


    ----------------------------------------------------------------------------
    -- ADC interface
    --
    -- Reads the external SPI ADC continuously. ADCDout always holds the most
    -- recent 10-bit conversion result and is updated every 16 clock cycles.
    ----------------------------------------------------------------------------
    ADC_Inst : entity work.ADC
    port map
    (
        clk         => clk_25MHz,
        rst         => rst,

        ------------------
        -- ADC Data Out --
        ------------------
        Dout        => ADCDout,
        Dout_Valid  => ADCDoutValid,

        ---------------------
        -- ADC SPI Signals --
        ---------------------
        SPI_SCLK    => SPI_SCLK,
        ADC_SDO     => ADC_SDO,
        ADC_CSn     => ADC_CSn
    );


    ----------------------------------------------------------------------------
    -- UART transmitter
    --
    -- Sends one byte to the PC each time UARTTxStart pulses (115200 baud, 8N1).
    -- The byte sent is the top 8 bits of the latest ADC result. The bottom
    -- 2 bits (ADCDout(1 downto 0)) are dropped so that one sample = one byte.
    ----------------------------------------------------------------------------
    UART_Inst : entity work.UART_Transmitter
    port map
    (
        clk         => clk_25MHz,
        rst         => rst,

        -------------
        -- Control --
        -------------
        TxStart     => UARTTxStart,
        TxData      => ADCDout(9 downto 2),

        -------------
        -- UART IO --
        -------------
        UART_TX     => uart_tx

    );

end rtl;
