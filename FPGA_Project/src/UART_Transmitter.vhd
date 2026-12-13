library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;

entity UART_Transmitter is
port
(
    clk         : in std_logic;     -- This is the 25MHz clock input to the FPGA
    rst         : in std_logic;     -- SW2 on the FPGA explorer
    
    -------------
    -- Control --
    -------------
    TxStart     : in std_logic;     -- This is an input that tells the UART transmitter to begin a new transmission
    TxData      : in std_logic_vector(7 downto 0); -- This is the data to be transmitted
    
    -------------
    -- UART IO --
    -------------
    UART_TX     : out std_logic

);
end entity;


architecture rtl of UART_Transmitter is

    signal ShiftEnable              : std_logic;
    signal ShiftReg                 : std_logic_vector(9 downto 0); -- 10 bits because, 1 Start bit, 8-Data bits, 1 stop bit.
    signal BitPeriodTimer           : unsigned(7 downto 0);

begin

    ShiftTransmitData:process(rst, clk)
    begin
        if rst = '1' then
            ShiftReg <= (others => '1');
            UART_TX <= '1'; -- Set the transmit line to its idle state, which is a logic 1.
        elsif rising_edge(clk) then
            
            if TxStart = '1' then
            -- Load our shift register
                ShiftReg <= '1' & TxData & '0'; -- Stop bit, 8-Data bits, Start bit
            elsif ShiftEnable = '1' then
            -- We want to shift out 1 bit of data.
            -- We do this by rotating our shift register
                ShiftReg <= '1' & ShiftReg(9 downto 1);
            end if; 
            
            if ShiftEnable = '1' then
                UART_TX <= ShiftReg(0);
            end if;
            
        end if;
    end process;
    
    
    
    BitPeriodProcess:process(rst, clk)
    begin
        if rst = '1' then
            ShiftEnable <= '1';
            BitPeriodTimer <= (others => '0');
        elsif rising_edge(clk) then
            if BitPeriodTimer = x"D8" then
                BitPeriodTimer <= (others => '0');
                ShiftEnable <= '1';
            else
                BitPeriodTimer <= BitPeriodTimer + 1;
                ShiftEnable <= '0';
            end if;
        end if;
    end process;


end rtl;