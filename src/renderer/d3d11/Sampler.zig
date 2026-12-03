//! A sampler (for custom shaders; the built-in shaders use the two the
//! render pass always binds, see RenderPass.zig).
const Self = @This();

const std = @import("std");
const com = @import("com.zig");

pub const Options = struct {
    device: *com.ID3D11Device,
    filter: u32 = com.FILTER_MIN_MAG_MIP_LINEAR,
    address: u32 = com.TEXTURE_ADDRESS_CLAMP,
};

pub const Error = error{Direct3DFailed};

sampler: *com.ID3D11SamplerState,

pub fn init(opts: Options) Error!Self {
    const desc: com.SAMPLER_DESC = .{
        .Filter = opts.filter,
        .AddressU = opts.address,
        .AddressV = opts.address,
        .AddressW = opts.address,
    };
    var sampler: ?*com.ID3D11SamplerState = null;
    try com.check(opts.device.createSamplerState(&desc, &sampler), "CreateSamplerState");
    return .{ .sampler = sampler.? };
}

pub fn deinit(self: Self) void {
    com.IUnknown.release(self.sampler);
}
