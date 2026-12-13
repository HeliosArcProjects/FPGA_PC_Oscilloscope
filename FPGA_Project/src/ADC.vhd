library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;
library work;
use work.all;

entity ADC is
port
(
    clk     : in std_logic;     -- FPGA's main input clock running at 25MHz
    rst     : in std_logic;     -- SW2 on the FPGA explorer board
    
    ------------------
    -- ADC Data Out --
    ------------------
    Dout        : out std_logic_vector(9 downto 0); -- ADC code word that we have just read
    Dout_Valid  : out std_logic;                    -- Asserted when the ADC code word is valid
    
    ---------------------
    -- ADC SPI Signals --
    ---------------------
    SPI_SCLK    : out std_logic;
    ADC_SDO     : in std_logic;
    ADC_CSn     : out std_logic
);
end entity;

architecture rtl of ADC is

    signal shift_reg    : std_logic_vector(11 downto 0);
    signal counter      : unsigned(3 downto 0);

begin

    SPI_SCLK <= clk; -- Out SPI clock is the same as our 25MHz input clock.
    
    
    ShiftRegister:process(rst, clk)
    begin
        if rst = '1' then
            shift_reg <= (others => '0');
        elsif falling_edge(clk) then
            shift_reg <= shift_reg(shift_reg'left-1 downto 0) & ADC_SDO;
        end if;
    end process;
    
    
    ChipSelect:process(rst, clk)
    begin
        if rst = '1' then
            ADC_CSn <= '1';
            counter <= x"F";
        elsif rising_edge(clk) then
            counter <= counter + 1;
            
            if counter = x"0" then
                ADC_CSn <= '0';
            elsif counter = x"C" then
                ADC_CSn <= '1';
            end if;
            
        end if;
    end process;
    
    
    DataOutCapture:process(rst, clk)
    begin
        if rst = '1' then
            Dout <= (others => '0');
            Dout_Valid <= '0';
        elsif rising_edge(clk) then
        
            if counter = x"C" then
                Dout <= shift_reg(9 downto 0);
            end if;
            
            if counter = x"C" then
                Dout_Valid <= '1';
            else
                Dout_Valid <= '0';
            end if;
            
        end if;
    end process;
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
    
   




end rtl;


