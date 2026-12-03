//! A 2D texture: font atlases, images, and custom shader render targets.
const Self = @This();

const std = @import("std");
const com = @import("com.zig");

const log = std.log.scoped(.d3d11);

pub const Options = struct {
    device: *com.ID3D11Device,
    context: *com.ID3D11DeviceContext,
    format: com.DXGI_FORMAT,
    bytes_per_pixel: u32,
    /// Also usable as a render target (custom shader passes).
    render_target: bool = false,
};

pub const Error = error{Direct3DFailed};

texture: *com.ID3D11Texture2D,
srv: *com.ID3D11ShaderResourceView,
rtv: ?*com.ID3D11RenderTargetView,
opts: Options,
width: usize,
height: usize,

pub fn init(
    opts: Options,
    width: usize,
    height: usize,
    data: ?[]const u8,
) Error!Self {
    const desc: com.TEXTURE2D_DESC = .{
        .Width = @intCast(@max(width, 1)),
        .Height = @intCast(@max(height, 1)),
        .Format = opts.format,
        .BindFlags = com.BIND_SHADER_RESOURCE |
            if (opts.render_target) com.BIND_RENDER_TARGET else 0,
    };
    const initial: ?com.SUBRESOURCE_DATA = if (data) |d| .{
        .pSysMem = d.ptr,
        .SysMemPitch = @intCast(width * opts.bytes_per_pixel),
    } else null;

    var texture: ?*com.ID3D11Texture2D = null;
    try com.check(opts.device.createTexture2D(&desc, if (initial) |*i| i else null, &texture), "CreateTexture2D");
    errdefer com.IUnknown.release(texture.?);

    var srv: ?*com.ID3D11ShaderResourceView = null;
    try com.check(opts.device.createShaderResourceView(texture.?, null, &srv), "CreateShaderResourceView(texture)");
    errdefer com.IUnknown.release(srv.?);

    var rtv: ?*com.ID3D11RenderTargetView = null;
    if (opts.render_target) {
        try com.check(opts.device.createRenderTargetView(texture.?, null, &rtv), "CreateRenderTargetView(texture)");
    }

    return .{
        .texture = texture.?,
        .srv = srv.?,
        .rtv = rtv,
        .opts = opts,
        .width = width,
        .height = height,
    };
}

pub fn deinit(self: Self) void {
    com.release(self.rtv);
    com.IUnknown.release(self.srv);
    com.IUnknown.release(self.texture);
}

/// Replace a region of the texture with tightly packed pixels.
pub fn replaceRegion(
    self: Self,
    x: usize,
    y: usize,
    width: usize,
    height: usize,
    data: []const u8,
) Error!void {
    if (width == 0 or height == 0) return;
    const box: com.BOX = .{
        .left = @intCast(x),
        .top = @intCast(y),
        .right = @intCast(x + width),
        .bottom = @intCast(y + height),
    };
    self.opts.context.updateSubresource(
        self.texture,
        0,
        &box,
        data.ptr,
        @intCast(width * self.opts.bytes_per_pixel),
        0,
    );
}
