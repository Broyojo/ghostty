//! A render target: an offscreen texture each frame is drawn into, then
//! copied to the swap chain to present (see Direct3D11.present).
const Self = @This();

const std = @import("std");
const com = @import("com.zig");

pub const Options = struct {
    device: *com.ID3D11Device,
    width: usize,
    height: usize,
    /// Write through an sRGB view, so that blending happens in linear
    /// space (alpha-blending = linear or linear-corrected).
    srgb: bool,
};

texture: *com.ID3D11Texture2D,
rtv: *com.ID3D11RenderTargetView,
width: usize,
height: usize,

pub fn init(opts: Options) !Self {
    // Typeless, so it can be viewed as sRGB for rendering and still be
    // copied to the (plain BGRA) swap chain buffer.
    const desc: com.TEXTURE2D_DESC = .{
        .Width = @intCast(@max(opts.width, 1)),
        .Height = @intCast(@max(opts.height, 1)),
        .Format = .b8g8r8a8_typeless,
        .BindFlags = com.BIND_RENDER_TARGET | com.BIND_SHADER_RESOURCE,
    };
    var texture: ?*com.ID3D11Texture2D = null;
    try com.check(opts.device.createTexture2D(&desc, null, &texture), "CreateTexture2D(target)");
    errdefer com.IUnknown.release(texture.?);

    const view: com.RENDER_TARGET_VIEW_DESC = .{
        .Format = if (opts.srgb) .b8g8r8a8_unorm_srgb else .b8g8r8a8_unorm,
        .ViewDimension = com.RTV_DIMENSION_TEXTURE2D,
    };
    var rtv: ?*com.ID3D11RenderTargetView = null;
    try com.check(opts.device.createRenderTargetView(texture.?, &view, &rtv), "CreateRenderTargetView(target)");

    return .{
        .texture = texture.?,
        .rtv = rtv.?,
        .width = opts.width,
        .height = opts.height,
    };
}

pub fn deinit(self: *Self) void {
    com.IUnknown.release(self.rtv);
    com.IUnknown.release(self.texture);
    self.* = undefined;
}
