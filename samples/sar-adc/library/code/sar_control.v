// The control logic of a converter that finds a voltage bit by bit
module sar_control #(
    parameter BITS = 8  // Bits of the number, as many as the DAC has
) (
    input                 clk,
    input                 above,   // The voltage is above that of the DAC
    output                sample,  // Takes a new voltage
    output reg [BITS-1:0] trial,   // For the DAC
    output reg [BITS-1:0] result,
    output reg            done     // There is a new result
);

// The bit that is being tried. None is while a voltage is taken.
reg [BITS-1:0] bit_;

assign sample = bit_ == 0;

// What is known with this bit: it stays when the voltage is above that of the DAC.
wire [BITS-1:0] known = above ? trial : trial & ~bit_;

always @(posedge clk) begin
    done <= bit_[0];

    if (sample) begin
        // The highest bit is the first.
        bit_  <= 1 << (BITS - 1);
        trial <= 1 << (BITS - 1);
    end else begin
        bit_  <= bit_ >> 1;
        trial <= known | bit_ >> 1;
        if (bit_[0])
            result <= known;
    end
end

endmodule
