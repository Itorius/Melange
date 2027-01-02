// Divides a clock
module divider #(
    parameter BY = 8  // By how much, 2 or more
) (
    input  clk,
    output slow
);

localparam WIDTH = $clog2(BY);

// Starts at 0, as everything without an initial value does.
reg [WIDTH-1:0] count;

always @(posedge clk)
    count <= count == BY - 1 ? 0 : count + 1;

assign slow = count >= BY / 2;

endmodule
