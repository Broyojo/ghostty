//! A render pass: a series of draw steps into one render target.
//!
//! Each step binds (matching shaders.hlsl):
//!   b0, b1       the uniforms, for both shader stages
//!   t0..         textures[0..]
//!   t(1+i)       buffers[i] for i >= 1 (read as Buffer<uint>)
//!   vertex slot  buffers[0]
//!   s0, s1       linear clamp and linear transparent-border samplers,
//!                unless the step brings its own samplers
const Self = @This();

const std = @import("std");
const com = @import("com.zig");

const Sampler = @import("Sampler.zig");
const Target = @import("Target.zig");
const Texture = @import("Texture.zig");
const Pipeline = @import("Pipeline.zig");
const bufferpkg = @import("buffer.zig");

pub const Options = struct {
    context: *com.ID3D11DeviceContext,
    rasterizer: *com.ID3D11RasterizerState,
    /// s0 and s1.
    samplers: [2]*com.ID3D11SamplerState,
    attachments: []const Attachment,

    pub const Attachment = struct {
        target: union(enum) {
            texture: Texture,
            target: Target,
        },
        clear_color: ?[4]f32 = null,
    };
};

pub const Primitive = enum { triangle, triangle_strip };

pub const Step = struct {
    pipeline: Pipeline,
    uniforms: ?bufferpkg.Handle = null,
    buffers: []const ?bufferpkg.Handle = &.{},
    textures: []const ?Texture = &.{},
    samplers: []const ?Sampler = &.{},
    draw: Draw,

    pub const Draw = struct {
        type: Primitive,
        vertex_count: usize,
        instance_count: usize = 1,
    };
};

opts: Options,
step_number: usize = 0,

pub fn begin(opts: Options) Self {
    return .{ .opts = opts };
}

pub fn step(self: *Self, s: Step) void {
    if (s.draw.instance_count == 0) return;
    const ctx = self.opts.context;
    const attachment = self.opts.attachments[0];

    const rtv: *com.ID3D11RenderTargetView, const width: usize, const height: usize = switch (attachment.target) {
        .target => |t| .{ t.rtv, t.width, t.height },
        .texture => |t| .{ t.rtv orelse return, t.width, t.height },
    };

    // Unbind shader resources first: the target may have been a shader
    // input in the previous pass (custom shaders), and Direct3D won't
    // bind a resource as both.
    const no_views: [8]?*com.ID3D11ShaderResourceView = @splat(null);
    ctx.psSetShaderResources(0, &no_views);
    ctx.vsSetShaderResources(0, &no_views);

    ctx.omSetRenderTargets(&.{rtv});
    ctx.rsSetViewports(&.{.{
        .Width = @floatFromInt(width),
        .Height = @floatFromInt(height),
    }});

    defer self.step_number += 1;
    if (self.step_number == 0) if (attachment.clear_color) |c| {
        ctx.clearRenderTargetView(rtv, &c);
    };

    ctx.rsSetState(self.opts.rasterizer);
    ctx.vsSetShader(s.pipeline.vs);
    ctx.psSetShader(s.pipeline.ps);
    ctx.iaSetInputLayout(s.pipeline.layout);
    ctx.iaSetPrimitiveTopology(switch (s.draw.type) {
        .triangle => com.PRIMITIVE_TOPOLOGY_TRIANGLELIST,
        .triangle_strip => com.PRIMITIVE_TOPOLOGY_TRIANGLESTRIP,
    });
    ctx.omSetBlendState(s.pipeline.blend);

    // The uniforms at b0 (our shaders) and b1 (custom shaders, whose
    // GLSL declares them at binding 1).
    const ubo: ?*com.ID3D11Buffer = if (s.uniforms) |u| u.buffer else null;
    const cbs: [2]?*com.ID3D11Buffer = .{ ubo, ubo };
    ctx.vsSetConstantBuffers(0, &cbs);
    ctx.psSetConstantBuffers(0, &cbs);

    // Textures at t0.., storage buffers after the first two slots.
    var views: [8]?*com.ID3D11ShaderResourceView = @splat(null);
    for (s.textures, 0..) |t, i| {
        if (i < views.len) views[i] = if (t) |tex| tex.srv else null;
    }
    if (s.buffers.len > 1) for (s.buffers[1..], 1..) |b, i| {
        if (1 + i < views.len) views[1 + i] = if (b) |buf| buf.srv else null;
    };
    ctx.vsSetShaderResources(0, &views);
    ctx.psSetShaderResources(0, &views);

    var samplers: [2]?*com.ID3D11SamplerState = .{ self.opts.samplers[0], self.opts.samplers[1] };
    for (s.samplers, 0..) |sampler, i| {
        if (i < samplers.len) if (sampler) |smp| {
            samplers[i] = smp.sampler;
        };
    }
    ctx.vsSetSamplers(0, &samplers);
    ctx.psSetSamplers(0, &samplers);

    const vertex_buffer: ?*com.ID3D11Buffer = if (s.buffers.len > 0)
        if (s.buffers[0]) |b| b.buffer else null
    else
        null;
    const stride: u32 = @intCast(s.pipeline.stride);
    ctx.iaSetVertexBuffers(0, &.{vertex_buffer}, &.{stride}, &.{0});

    ctx.drawInstanced(
        @intCast(s.draw.vertex_count),
        @intCast(s.draw.instance_count),
        0,
        0,
    );
}

pub fn complete(self: *const Self) void {
    _ = self;
}
