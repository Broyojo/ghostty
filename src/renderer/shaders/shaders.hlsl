// The Direct3D 11 renderer's shaders (Windows). The same pipelines as the
// Metal (shaders.metal) and OpenGL (glsl/) renderers: Direct3D shares
// Metal's conventions (top-left origin, pixel-space fragment positions),
// and the color handling is the GLSL version's (sRGB, no Display P3).
//
// Shader model 4.0, so Direct3D 10-class hardware and WARP can run it.
//
// Bindings (see d3d11/RenderPass.zig):
//   b0     the uniforms
//   t0-t1  textures[0..1]
//   t2     buffers[1] (cell background colors)
//   s0     linear, clamped to the edge
//   s1     linear, transparent outside the texture

cbuffer Globals : register(b0) {
  float4x4 projection_matrix;
  float2 screen_size;
  float2 cell_size;
  uint grid_size_packed_2u16;
  float4 grid_padding;
  uint padding_extend;
  float min_contrast;
  uint cursor_pos_packed_2u16;
  uint cursor_color_packed_4u8;
  uint bg_color_packed_4u8;
  uint bools;
};

// bools
static const uint CURSOR_WIDE = 1u;
static const uint USE_DISPLAY_P3 = 2u;
static const uint USE_LINEAR_BLENDING = 4u;
static const uint USE_LINEAR_CORRECTION = 8u;

// padding_extend
static const uint EXTEND_LEFT = 1u;
static const uint EXTEND_RIGHT = 2u;
static const uint EXTEND_UP = 4u;
static const uint EXTEND_DOWN = 8u;

SamplerState sampler_clamp : register(s0);
SamplerState sampler_border : register(s1);

uint4 unpack4u8(uint v) {
  return uint4(v & 0xFFu, (v >> 8) & 0xFFu, (v >> 16) & 0xFFu, (v >> 24) & 0xFFu);
}

uint2 unpack2u16(uint v) {
  return uint2(v & 0xFFFFu, (v >> 16) & 0xFFFFu);
}

bool use_linear_blending() { return (bools & USE_LINEAR_BLENDING) != 0; }
bool use_linear_correction() { return (bools & USE_LINEAR_CORRECTION) != 0; }

float luminance(float3 color) {
  return dot(color, float3(0.2126f, 0.7152f, 0.0722f));
}

float contrast_ratio(float3 color1, float3 color2) {
  float l1 = luminance(color1) + 0.05;
  float l2 = luminance(color2) + 0.05;
  return max(l1, l2) / min(l1, l2);
}

float4 contrasted_color(float min_ratio, float4 fg, float4 bg) {
  float ratio = contrast_ratio(fg.rgb, bg.rgb);
  if (ratio < min_ratio) {
    float white_ratio = contrast_ratio(float3(1.0, 1.0, 1.0), bg.rgb);
    float black_ratio = contrast_ratio(float3(0.0, 0.0, 0.0), bg.rgb);
    if (white_ratio > black_ratio) {
      return float4(1.0, 1.0, 1.0, 1.0);
    } else {
      return float4(0.0, 0.0, 0.0, 1.0);
    }
  }
  return fg;
}

float4 linearize(float4 srgb) {
  float3 lower = srgb.rgb / 12.92;
  float3 higher = pow((srgb.rgb + 0.055) / 1.055, 2.4);
  return float4(srgb.rgb <= 0.04045 ? lower : higher, srgb.a);
}

float linearize(float v) {
  return v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4);
}

float4 unlinearize(float4 lin) {
  float3 lower = lin.rgb * 12.92;
  float3 higher = pow(max(lin.rgb, 0.0), 1.0 / 2.4) * 1.055 - 0.055;
  return float4(lin.rgb <= 0.0031308 ? lower : higher, lin.a);
}

float unlinearize(float v) {
  return v <= 0.0031308 ? v * 12.92 : pow(v, 1.0 / 2.4) * 1.055 - 0.055;
}

// An 8-bit sRGB color, premultiplied, and linear if requested.
float4 load_color(uint4 in_color, bool linear_) {
  float4 color = float4(in_color) / 255.0;
  if (linear_) color = linearize(color);
  color.rgb *= color.a;
  return color;
}

// --------------------------------------------------------------------------
// A triangle covering the whole screen.

struct FullScreenOut {
  float4 position : SV_Position;
};

FullScreenOut full_screen_vs(uint vid : SV_VertexID) {
  FullScreenOut output;
  output.position = float4(
    (vid == 2) ? 3.0 : -1.0,
    (vid == 0) ? -3.0 : 1.0,
    1.0,
    1.0);
  return output;
}

// --------------------------------------------------------------------------
// Background color

float4 bg_color_ps(FullScreenOut input) : SV_Target {
  return load_color(unpack4u8(bg_color_packed_4u8), use_linear_blending());
}

// --------------------------------------------------------------------------
// Background image

Texture2D bg_image_texture : register(t0);

static const uint BG_IMAGE_POSITION = 15u;
static const uint BG_IMAGE_TL = 0u;
static const uint BG_IMAGE_TC = 1u;
static const uint BG_IMAGE_TR = 2u;
static const uint BG_IMAGE_ML = 3u;
static const uint BG_IMAGE_MC = 4u;
static const uint BG_IMAGE_MR = 5u;
static const uint BG_IMAGE_BL = 6u;
static const uint BG_IMAGE_BC = 7u;
static const uint BG_IMAGE_BR = 8u;
static const uint BG_IMAGE_FIT = 3u << 4;
static const uint BG_IMAGE_CONTAIN = 0u << 4;
static const uint BG_IMAGE_COVER = 1u << 4;
static const uint BG_IMAGE_STRETCH = 2u << 4;
static const uint BG_IMAGE_NO_FIT = 3u << 4;
static const uint BG_IMAGE_REPEAT = 1u << 6;

struct BgImageIn {
  float opacity : TEXCOORD0;
  uint info : TEXCOORD1;
};

struct BgImageOut {
  float4 position : SV_Position;
  nointerpolation float4 bg_color : COLOR0;
  nointerpolation float2 offset : TEXCOORD0;
  nointerpolation float2 scale : TEXCOORD1;
  nointerpolation float opacity : TEXCOORD2;
  nointerpolation uint repeat : TEXCOORD3;
};

BgImageOut bg_image_vs(uint vid : SV_VertexID, BgImageIn input) {
  BgImageOut output;
  output.position = float4(
    (vid == 2) ? 3.0 : -1.0,
    (vid == 0) ? -3.0 : 1.0,
    1.0,
    1.0);
  output.opacity = input.opacity;
  output.repeat = (input.info & BG_IMAGE_REPEAT) == BG_IMAGE_REPEAT ? 1u : 0u;

  uint tex_w, tex_h;
  bg_image_texture.GetDimensions(tex_w, tex_h);
  float2 tex_size = float2(tex_w, tex_h);
  float2 dest_size = tex_size;
  uint fit = input.info & BG_IMAGE_FIT;
  if (fit == BG_IMAGE_CONTAIN) {
    float s = min(screen_size.x / tex_size.x, screen_size.y / tex_size.y);
    dest_size = tex_size * s;
  } else if (fit == BG_IMAGE_COVER) {
    float s = max(screen_size.x / tex_size.x, screen_size.y / tex_size.y);
    dest_size = tex_size * s;
  } else if (fit == BG_IMAGE_STRETCH) {
    dest_size = screen_size;
  }

  float2 start = float2(0.0, 0.0);
  float2 mid = (screen_size - dest_size) / 2;
  float2 end = screen_size - dest_size;
  float2 dest_offset = mid;
  uint pos = input.info & BG_IMAGE_POSITION;
  if (pos == BG_IMAGE_TL) dest_offset = float2(start.x, start.y);
  else if (pos == BG_IMAGE_TC) dest_offset = float2(mid.x, start.y);
  else if (pos == BG_IMAGE_TR) dest_offset = float2(end.x, start.y);
  else if (pos == BG_IMAGE_ML) dest_offset = float2(start.x, mid.y);
  else if (pos == BG_IMAGE_MC) dest_offset = float2(mid.x, mid.y);
  else if (pos == BG_IMAGE_MR) dest_offset = float2(end.x, mid.y);
  else if (pos == BG_IMAGE_BL) dest_offset = float2(start.x, end.y);
  else if (pos == BG_IMAGE_BC) dest_offset = float2(mid.x, end.y);
  else if (pos == BG_IMAGE_BR) dest_offset = float2(end.x, end.y);

  output.offset = dest_offset;
  output.scale = tex_size / dest_size;

  uint4 bg = unpack4u8(bg_color_packed_4u8);
  output.bg_color = float4(
    load_color(uint4(bg.rgb, 255), use_linear_blending()).rgb,
    float(bg.a) / 255.0);
  return output;
}

float4 bg_image_ps(BgImageOut input) : SV_Target {
  uint tex_w, tex_h;
  bg_image_texture.GetDimensions(tex_w, tex_h);
  float2 tex_size = float2(tex_w, tex_h);
  float2 tex_coord = (input.position.xy - input.offset) * input.scale;
  if (input.repeat != 0) {
    tex_coord = fmod(fmod(tex_coord, tex_size) + tex_size, tex_size);
  }

  // Outside the image is transparent (the border sampler).
  float4 rgba = bg_image_texture.Sample(sampler_border, tex_coord / tex_size);
  if (!use_linear_blending()) rgba = unlinearize(rgba);
  rgba.rgb *= rgba.a;

  rgba *= min(input.opacity, 1.0 / input.bg_color.a);
  rgba += max(float4(0.0, 0.0, 0.0, 0.0), float4(input.bg_color.rgb, 1.0) * (1.0 - rgba.a));
  rgba *= input.bg_color.a;
  return rgba;
}

// --------------------------------------------------------------------------
// Cell backgrounds

Buffer<uint> cell_bg_colors : register(t2);

float4 cell_bg_ps(FullScreenOut input) : SV_Target {
  uint2 grid_size = unpack2u16(grid_size_packed_2u16);
  int2 grid_pos = int2(floor((input.position.xy - grid_padding.wx) / cell_size));
  float4 bg = float4(0.0, 0.0, 0.0, 0.0);

  if (grid_pos.x < 0) {
    if ((padding_extend & EXTEND_LEFT) != 0) grid_pos.x = 0;
    else return bg;
  } else if (grid_pos.x > int(grid_size.x) - 1) {
    if ((padding_extend & EXTEND_RIGHT) != 0) grid_pos.x = int(grid_size.x) - 1;
    else return bg;
  }

  if (grid_pos.y < 0) {
    if ((padding_extend & EXTEND_UP) != 0) grid_pos.y = 0;
    else return bg;
  } else if (grid_pos.y > int(grid_size.y) - 1) {
    if ((padding_extend & EXTEND_DOWN) != 0) grid_pos.y = int(grid_size.y) - 1;
    else return bg;
  }

  uint packed_color = cell_bg_colors.Load(grid_pos.y * int(grid_size.x) + grid_pos.x);
  return load_color(unpack4u8(packed_color), use_linear_blending());
}

// --------------------------------------------------------------------------
// Cell text

Texture2D atlas_grayscale : register(t0);
Texture2D atlas_color : register(t1);

static const uint ATLAS_GRAYSCALE = 0u;
static const uint ATLAS_COLOR = 1u;
static const uint NO_MIN_CONTRAST = 1u;
static const uint IS_CURSOR_GLYPH = 2u;

struct CellTextIn {
  uint2 glyph_pos : TEXCOORD0;
  uint2 glyph_size : TEXCOORD1;
  int2 bearings : TEXCOORD2;
  uint2 grid_pos : TEXCOORD3;
  uint4 color : TEXCOORD4;
  uint atlas : TEXCOORD5;
  uint bools_ : TEXCOORD6;
};

struct CellTextOut {
  float4 position : SV_Position;
  nointerpolation uint atlas : TEXCOORD0;
  nointerpolation float4 color : COLOR0;
  nointerpolation float4 bg_color : COLOR1;
  float2 tex_coord : TEXCOORD1;
};

CellTextOut cell_text_vs(uint vid : SV_VertexID, CellTextIn input) {
  uint2 grid_size = unpack2u16(grid_size_packed_2u16);
  uint2 cursor_pos = unpack2u16(cursor_pos_packed_2u16);
  bool cursor_wide = (bools & CURSOR_WIDE) != 0;

  // The quad's corner for this vertex of the triangle strip:
  // 0 = top left, 1 = top right, 2 = bottom left, 3 = bottom right.
  float2 corner = float2(
    (vid == 1 || vid == 3) ? 1.0 : 0.0,
    (vid == 2 || vid == 3) ? 1.0 : 0.0);

  CellTextOut output;
  output.atlas = input.atlas;

  float2 size = float2(input.glyph_size);
  float2 offset = float2(input.bearings);
  // Bearings are from the baseline; y goes down here.
  offset.y = cell_size.y - offset.y;

  float2 cell_pos = cell_size * float2(input.grid_pos) + size * corner + offset;
  output.position = mul(projection_matrix, float4(cell_pos.x, cell_pos.y, 0.0, 1.0));
  output.tex_coord = float2(input.glyph_pos) + float2(input.glyph_size) * corner;

  // Colors are always linear here so that contrast calculations are right;
  // the fragment shader converts them back if blending isn't linear.
  output.color = load_color(input.color, true);
  uint packed_bg = cell_bg_colors.Load(input.grid_pos.y * grid_size.x + input.grid_pos.x);
  output.bg_color = load_color(unpack4u8(packed_bg), true);
  float4 global_bg = load_color(unpack4u8(bg_color_packed_4u8), true);
  output.bg_color += global_bg * (1.0 - output.bg_color.a);

  if (min_contrast > 1.0 && (input.bools_ & NO_MIN_CONTRAST) == 0) {
    output.color = contrasted_color(min_contrast, output.color, output.bg_color);
  }

  bool is_cursor_pos = (
      input.grid_pos.x == cursor_pos.x ||
      (cursor_wide && input.grid_pos.x == cursor_pos.x + 1)
    ) && input.grid_pos.y == cursor_pos.y;
  if ((input.bools_ & IS_CURSOR_GLYPH) == 0 && is_cursor_pos) {
    output.color = load_color(unpack4u8(cursor_color_packed_4u8), true);
  }

  return output;
}

float4 cell_text_ps(CellTextOut input) : SV_Target {
  // The atlases are addressed in pixels, sampled nearest.
  int3 texel = int3(floor(input.tex_coord), 0);

  if (input.atlas == ATLAS_COLOR) {
    float4 color = atlas_color.Load(texel);
    if (use_linear_blending() && color.a > 0.0) {
      color.rgb /= color.a;
      color = linearize(color);
      color.rgb *= color.a;
    }
    return color;
  }

  float4 color = input.color;
  if (!use_linear_blending()) {
    color.rgb /= color.a;
    color = unlinearize(color);
    color.rgb *= color.a;
  }

  float a = atlas_grayscale.Load(texel).r;

  if (use_linear_correction()) {
    float4 bg = input.bg_color;
    float fg_l = luminance(color.rgb);
    float bg_l = luminance(bg.rgb);
    if (abs(fg_l - bg_l) > 0.001) {
      float blend_l = linearize(unlinearize(fg_l) * a + unlinearize(bg_l) * (1.0 - a));
      a = clamp((blend_l - bg_l) / (fg_l - bg_l), 0.0, 1.0);
    }
  }

  return color * a;
}

// --------------------------------------------------------------------------
// Images (Kitty graphics)

Texture2D image_texture : register(t0);

struct ImageIn {
  float2 grid_pos : TEXCOORD0;
  float2 cell_offset : TEXCOORD1;
  float4 source_rect : TEXCOORD2;
  float2 dest_size : TEXCOORD3;
};

struct ImageOut {
  float4 position : SV_Position;
  float2 tex_coord : TEXCOORD0;
};

ImageOut image_vs(uint vid : SV_VertexID, ImageIn input) {
  float2 corner = float2(
    (vid == 1 || vid == 3) ? 1.0 : 0.0,
    (vid == 2 || vid == 3) ? 1.0 : 0.0);

  ImageOut output;
  output.tex_coord = input.source_rect.xy + input.source_rect.zw * corner;

  float2 image_pos = cell_size * input.grid_pos + input.cell_offset;
  image_pos += input.dest_size * corner;
  output.position = mul(projection_matrix, float4(image_pos.x, image_pos.y, 0.0, 1.0));
  return output;
}

float4 image_ps(ImageOut input) : SV_Target {
  uint tex_w, tex_h;
  image_texture.GetDimensions(tex_w, tex_h);
  float4 rgba = image_texture.Sample(sampler_clamp, input.tex_coord / float2(tex_w, tex_h));
  if (!use_linear_blending()) rgba = unlinearize(rgba);
  rgba.rgb *= rgba.a;
  return rgba;
}
