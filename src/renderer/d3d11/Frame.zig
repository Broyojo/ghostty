//! A frame: render passes into a target, then presenting it.
const Self = @This();

const std = @import("std");

const Renderer = @import("../generic.zig").Renderer(Direct3D11);
const Direct3D11 = @import("../Direct3D11.zig");
const Target = @import("Target.zig");
const RenderPass = @import("RenderPass.zig");
const Health = @import("../../renderer.zig").Health;

const log = std.log.scoped(.d3d11);

pub const Options = struct {};

renderer: *Renderer,
target: *Target,

pub fn begin(
    opts: Options,
    renderer: *Renderer,
    target: *Target,
) !Self {
    _ = opts;
    return .{
        .renderer = renderer,
        .target = target,
    };
}

pub inline fn renderPass(
    self: *const Self,
    attachments: []const RenderPass.Options.Attachment,
) RenderPass {
    const api = &self.renderer.api;
    return RenderPass.begin(.{
        .context = api.context,
        .rasterizer = api.rasterizer,
        .samplers = api.samplers,
        .attachments = attachments,
    });
}

/// Present the target, then tell the renderer the frame is done.
pub fn complete(self: *const Self, sync: bool) void {
    _ = sync;
    const health: Health = if (self.renderer.api.present(self.target.*)) |_|
        .healthy
    else |err| health: {
        log.warn("failed to present err={}", .{err});
        break :health .unhealthy;
    };
    self.renderer.frameCompleted(health);
}
