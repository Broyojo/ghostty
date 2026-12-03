//! The app-scoped render device. Each Direct3D 11 renderer creates its own
//! ID3D11Device (see Direct3D11.zig): a device's immediate context may only
//! be used by one thread at a time, and every surface renders on its own
//! thread. So there's nothing shared to set up here.
const Device = @This();

const std = @import("std");
const Allocator = std.mem.Allocator;

pub const Options = struct {};

pub fn init(alloc: Allocator, options: Options) !*Device {
    _ = options;
    const self = try alloc.create(Device);
    self.* = .{};
    return self;
}

pub fn deinit(self: *Device, alloc: Allocator) void {
    alloc.destroy(self);
}
