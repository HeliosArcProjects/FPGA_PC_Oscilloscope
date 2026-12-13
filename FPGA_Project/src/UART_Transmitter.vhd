--------------------------------------------------------------------------------
-- File        : UART_Transmitter.vhd
-- Description : Simple UART transmitter, 115200 baud, 8N1.
--
-- Overview
-- --------
-- A UART sends one byte as a "frame" of 10 bits on a single wire. The line
-- sits at '1' when idle:
--
--      idle | start | D0 | D1 | D2 | D3 | D4 | D5 | D6 | D7 | stop | idle
--       1   |   0   |      8 data bits, LSB first          |  1   |  1
--
-- Every bit lasts for one "bit period". At 115200 baud a bit period is
-- 1 / 115200 = 8.68 us.
--
-- How this design works
-- ---------------------
--   * BitPeriodProcess: a free-running timer that produces a one-clock pulse
--     (ShiftEnable) once every bit period.
--   * ShiftTransmitData: when TxStart is high, the 10-bit frame
--     (stop bit, 8 data bits, start bit) is loaded into ShiftReg. Then, on
--     every ShiftEnable pulse, bit 0 of ShiftReg is copied to UART_TX and
--     ShiftReg shifts one place to the right, ready for the next bit.
--     A '1' is shifted in at the top each time. So once all 10 bits have been
--     sent, ShiftReg is all '1's and the line stays in the idle state.
--
-- Because UART_TX only changes on a ShiftEnable pulse, every bit lasts
-- exactly one bit period. The bit timer is not reset by TxStart, so the start
-- bit begins at the next ShiftEnable pulse after TxStart. That is a delay of
-- up to one bit period (217 clocks), which does not matter for a UART.
--
-- Important: there is no "busy" output. TxStart must not pulse again until
-- the current frame has finished (10 bit periods = 2170 clocks = 86.8 us).
-- If it does, ShiftReg is reloaded and the byte in progress is cut short.
-- In this design TxStart pulses every 5000 clocks, so this is never a problem.
--------------------------------------------------------------------------------

library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;

entity UART_Transmitter is
port
(
    clk         : in std_logic;     -- This is the 25MHz clock input to the FPGA
    rst         : in std_logic;     -- Active-high reset (SW2 on the FPGA Explorer board, inverted at the top level)

    -------------
    -- Control --
    -------------
    TxStart     : in std_logic;     -- One-clock pulse: start sending TxData
    TxData      : in std_logic_vector(7 downto 0); -- This is the data to be transmitted (read when TxStart is high)

    -------------
    -- UART IO --
    -------------
    UART_TX     : out std_logic     -- Serial output. '1' when idle

);
end entity;


architecture rtl of UART_Transmitter is

    signal ShiftEnable              : std_logic;                    -- One-clock pulse at the start of each bit period
    signal ShiftReg                 : std_logic_vector(9 downto 0); -- 10 bits because, 1 Start bit, 8-Data bits, 1 stop bit.
    signal BitPeriodTimer           : unsigned(7 downto 0);         -- Counts clock cycles within one bit period (0 to 216)

begin

    ----------------------------------------------------------------------------
    -- ShiftTransmitData
    --
    -- Loads the frame into the shift register and sends it out one bit at a
    -- time, starting with bit 0 (the start bit).
    --
    -- After loading, ShiftReg holds:
    --
    --      bit:   9      8    7    6    5    4    3    2    1     0
    --           stop | D7 | D6 | D5 | D4 | D3 | D2 | D1 | D0 | start
    --            '1'                                            '0'
    --
    -- Shifting right means the bits leave in the order start, D0 ... D7, stop,
    -- which is the order a UART frame needs (data LSB first).
    --
    -- If TxStart and ShiftEnable are high on the same clock, the load wins:
    -- ShiftReg is loaded, and UART_TX takes the old ShiftReg(0) (the idle '1').
    ----------------------------------------------------------------------------
    ShiftTransmitData:process(rst, clk)
    begin
        if rst = '1' then
            ShiftReg <= (others => '1');
            UART_TX <= '1'; -- Set the transmit line to its idle state, which is a logic 1.
        elsif rising_edge(clk) then

            if TxStart = '1' then
                -- Load our shift register with the complete frame
                ShiftReg <= '1' & TxData & '0'; -- Stop bit, 8-Data bits, Start bit
            elsif ShiftEnable = '1' then
                -- Move on to the next bit: shift right by one place and fill
                -- the top with '1' (the idle level).
                ShiftReg <= '1' & ShiftReg(9 downto 1);
            end if;

            -- Drive the output once per bit period. ShiftReg(0) is the bit to
            -- send now (this is its value before this clock's shift).
            if ShiftEnable = '1' then
                UART_TX <= ShiftReg(0);
            end if;

        end if;
    end process;


    ----------------------------------------------------------------------------
    -- BitPeriodProcess
    --
    -- Sets the baud rate. BitPeriodTimer counts from 0 up to x"D8" (216) and
    -- then back to 0, so one full count takes 217 clock cycles:
    --
    --      25 MHz / 217 = 115,207 baud   (0.006% faster than 115200, well
    --                                     within UART tolerance)
    --
    -- ShiftEnable is high for one clock cycle each time the timer wraps, and
    -- low the rest of the time. The timer runs all the time, whether or not
    -- a byte is being sent.
    --
    -- To change the baud rate, change the compare value:
    --      compare value = (25 MHz / baud rate) - 1
    -- (BitPeriodTimer is 8 bits, so the largest compare value is 255.)
    --
    -- ShiftEnable is '1' during reset. This is harmless, because ShiftReg is
    -- all '1's (idle) when reset is released.
    ----------------------------------------------------------------------------
    BitPeriodProcess:process(rst, clk)
    begin
        if rst = '1' then
            ShiftEnable <= '1';
            BitPeriodTimer <= (others => '0');
        elsif rising_edge(clk) then
            if BitPeriodTimer = x"D8" then      -- x"D8" = 216: end of the bit period
                BitPeriodTimer <= (others => '0');
                ShiftEnable <= '1';
            else
                BitPeriodTimer <= BitPeriodTimer + 1;
                ShiftEnable <= '0';
            end if;
        end if;
    end process;


end rtl;
