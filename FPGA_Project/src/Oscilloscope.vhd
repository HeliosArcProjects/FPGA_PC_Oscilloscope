library ieee;
use ieee.std_logic_1164.all;
use ieee.numeric_std.all;

entity Oscilloscope is
port
(
    clk_25MHz       : in std_logic;
    rst_n           : in std_logic;
    
    ----------
    -- UART --
    ----------
    uart_tx         : out std_logic;
    
    
    -------------
    -- ADC SPI --
    -------------
    SPI_SCLK        : out std_logic;
    ADC_SDO         : in std_logic;
    ADC_CSn         : out std_logic
);
end entity;

architecture rtl of Oscilloscope is

    signal rst                  : std_logic;
    
    signal ADCDoutValid         : std_logic;
    signal UARTTxStart          : std_logic;
    signal SamplePeriod         : unsigned(15 downto 0);
    signal ADCDout              : std_logic_vector(9 downto 0);

begin

    rst <= not(rst_n);
    
    
    SetSubSamplingFrequency:process(rst, clk_25MHz)
    begin
        if rst = '1' then
            SamplePeriod <= (others => '0');
            UARTTxStart <= '0';
        elsif rising_edge(clk_25MHz) then
            
            if SamplePeriod = x"1387" then
                SamplePeriod <= (others => '0');
                UARTTxStart <= '1';
            else
                SamplePeriod <= SamplePeriod + 1;
                UARTTxStart <= '0';
            end if;
            
        end if;
    end process;
    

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









