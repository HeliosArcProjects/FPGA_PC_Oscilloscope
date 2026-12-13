--------------------------------------------------------------------------------
-- File        : ADC.vhd
-- Description : Reads a 10-bit SPI ADC continuously.
--
-- Overview
-- --------
-- The ADC is a serial (SPI) device. A conversion is started by pulling its
-- chip select (ADC_CSn) low. The ADC then sends its result one bit at a time
-- on ADC_SDO, MSB first, timed by the clock we give it on SPI_SCLK.
--
-- This block:
--   * uses the 25 MHz system clock directly as the SPI clock (SPI_SCLK),
--   * shifts ADC_SDO into a 12-bit shift register on every falling clock edge,
--   * uses a 4-bit counter (0 to 15) to frame each conversion: ADC_CSn is low
--     for 12 clock cycles and high for 4, so one conversion takes 16 clocks,
--   * copies the 10-bit result to Dout at the end of each frame and pulses
--     Dout_Valid high for one clock.
--
-- Conversion rate = 25 MHz / 16 = 1.5625 million conversions per second.
--
-- Frame timing (counter value during each clock cycle)
-- -----------------------------------------------------
--
--   counter    :  15 |  0 |  1 |  2 | ... | 11 | 12 | 13 | 14 | 15 |  0
--   ADC_CSn    :  hi | hi | lo | lo | ... | lo | lo | hi | hi | hi | hi
--   Dout_Valid :   0 |  0 |  0 |  0 | ... |  0 |  0 |  1 |  0 |  0 |  0
--
--   * ADC_CSn goes low on the rising edge at the end of the counter = 0
--     cycle, so it is low while counter = 1 to 12.
--   * It goes high on the rising edge at the end of the counter = 12 cycle.
--     On that same edge Dout is updated and Dout_Valid goes high, so
--     Dout_Valid is high while counter = 13.
--   * While ADC_CSn is low there are 12 falling clock edges, so the shift
--     register holds the 12 bits the ADC sent in this frame (first bit in
--     shift_reg(11), last bit in shift_reg(0)).
--   * Dout takes the last 10 of those bits, shift_reg(9 downto 0). The first
--     2 bits, shift_reg(11 downto 10), are not used. They are the leading
--     zero bits the ADC sends before the conversion result. (Check the ADC
--     datasheet for the exact frame format of your part.)
--
-- Notes
-- -----
--   * SPI_SCLK runs all the time, including while ADC_CSn is high.
--   * The shift register also runs all the time. Only the bits captured
--     while ADC_CSn is low are used.
--   * The input data is sampled on the falling edge of clk, while all other
--     logic in the design uses the rising edge.
--------------------------------------------------------------------------------

library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;
library work;
use work.all;

entity ADC is
port
(
    clk     : in std_logic;     -- FPGA's main input clock running at 25MHz
    rst     : in std_logic;     -- Active-high reset (SW2 on the FPGA Explorer board, inverted at the top level)

    ------------------
    -- ADC Data Out --
    ------------------
    Dout        : out std_logic_vector(9 downto 0); -- Latest 10-bit ADC result. Holds its value until the next frame (16 clocks)
    Dout_Valid  : out std_logic;                    -- High for one clock cycle when Dout has just been updated

    ---------------------
    -- ADC SPI Signals --
    ---------------------
    SPI_SCLK    : out std_logic;    -- SPI clock to the ADC (a copy of clk, 25 MHz)
    ADC_SDO     : in std_logic;     -- Serial data from the ADC, MSB first
    ADC_CSn     : out std_logic     -- Active-low chip select. Low = conversion in progress
);
end entity;

architecture rtl of ADC is

    signal shift_reg    : std_logic_vector(11 downto 0);    -- Collects the 12 bits received in each frame
    signal counter      : unsigned(3 downto 0);             -- Position within the 16-clock frame (0 to 15)

begin

    -- Our SPI clock is the same as our 25MHz input clock.
    SPI_SCLK <= clk;


    ----------------------------------------------------------------------------
    -- ShiftRegister
    --
    -- On every falling edge of the clock, shift the register one place to the
    -- left and put the new bit from the ADC into bit 0. Because the ADC sends
    -- its MSB first, after 12 falling edges the first bit received is in
    -- shift_reg(11) and the most recent bit is in shift_reg(0).
    ----------------------------------------------------------------------------
    ShiftRegister:process(rst, clk)
    begin
        if rst = '1' then
            shift_reg <= (others => '0');
        elsif falling_edge(clk) then
            shift_reg <= shift_reg(shift_reg'left-1 downto 0) & ADC_SDO;
        end if;
    end process;


    ----------------------------------------------------------------------------
    -- ChipSelect
    --
    -- counter is a free-running 4-bit counter: 0, 1, 2 ... 15, 0, 1 ...
    -- (it wraps from 15 back to 0 on its own), so each frame is 16 clocks.
    -- It is reset to x"F" so that the first count after reset is 0.
    --
    -- The comparisons below use the value of counter before this clock
    -- edge's increment:
    --   * counter = 0  -> pull ADC_CSn low  (start of conversion)
    --   * counter = 12 -> set ADC_CSn high  (end of conversion)
    -- So ADC_CSn is low for 12 clock cycles and high for 4.
    ----------------------------------------------------------------------------
    ChipSelect:process(rst, clk)
    begin
        if rst = '1' then
            ADC_CSn <= '1';                 -- ADC deselected during reset
            counter <= x"F";
        elsif rising_edge(clk) then
            counter <= counter + 1;         -- Wraps from 15 to 0

            if counter = x"0" then
                ADC_CSn <= '0';             -- Start of frame: select the ADC
            elsif counter = x"C" then
                ADC_CSn <= '1';             -- x"C" = 12: end of frame, deselect the ADC
            end if;

        end if;
    end process;


    ----------------------------------------------------------------------------
    -- DataOutCapture
    --
    -- On the same clock edge that ADC_CSn goes high (counter = 12), all the
    -- bits of this frame have been shifted in. Copy the 10-bit result to Dout
    -- and pulse Dout_Valid high for one clock cycle.
    --
    -- Dout keeps this value until the next frame, 16 clocks later.
    ----------------------------------------------------------------------------
    DataOutCapture:process(rst, clk)
    begin
        if rst = '1' then
            Dout <= (others => '0');
            Dout_Valid <= '0';
        elsif rising_edge(clk) then

            -- Capture the 10-bit result (the last 10 bits received)
            if counter = x"C" then
                Dout <= shift_reg(9 downto 0);
            end if;

            -- Dout_Valid is high only on the clock cycle after a capture
            if counter = x"C" then
                Dout_Valid <= '1';
            else
                Dout_Valid <= '0';
            end if;

        end if;
    end process;

end rtl;
