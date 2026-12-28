// TinyClips 3D app icon: the extruded "enamel" mark from the 3.0 launch video
// (jamesmontemagno/tiny-clips-marketing, marketing/hype-video/src/release-30/light.js),
// with the palette exposed as uniforms. Rendered by render-3d-icon.mjs.
#version 300 es
precision highp float;
in vec2 uv;
out vec4 pixel;

mat2 turn(float a) { return mat2(cos(a),sin(a),-sin(a),cos(a)); }

uniform vec4 pose;
uniform vec4 tilt;
uniform vec3 dyeLow;   // bottom-left body colour
uniform vec3 dyeHigh;  // top-right body colour
uniform vec3 accent;   // edge track, side shading and rim tint
uniform vec3 strip;    // coloured studio strip light
float extrusion(float d, float z, float r) {
  vec2 v = vec2(d, z);
  return min(max(d,z),0.) + length(max(v,0.)) - r;
}
float squircle(vec2 p) {
  vec2 q = abs(p)-.505;
  return min(max(q.x,q.y),0.) + length(max(q,0.))-.495;
}
float marks(vec2 p) {
  vec2 f = abs(p)-.625;
  f = vec2(min(f.x,f.y),max(f.x,f.y));
  float elbow = length(vec2(f.x-clamp(f.x,-.437,0.), f.y))-.05;
  return min(length(p)-.2,elbow);
}
float blue(vec3 p) { return extrusion(squircle(p.xy)+.085,abs(p.z)-.095,.085); }
float white(vec3 p) { return extrusion(marks(p.xy)+.014, abs(p.z-.191)-.012, .014); }
float surface(vec3 p) { return min(blue(p),white(p)); }
vec3 local(vec3 p) {
  p.xy = turn(-tilt.z)*p.xy;
  p.xz = turn(-tilt.y)*p.xz;
  p.yz = turn(-tilt.x)*p.yz;
  return p;
}
vec3 world(vec3 p) {
  p.yz = turn(tilt.x)*p.yz;
  p.xz = turn(tilt.y)*p.xz;
  p.xy = turn(tilt.z)*p.xy;
  return p;
}
float boxLight(float d, float w) { return 1.-smoothstep(w-.018,w+.025,abs(d)); }
vec3 lights(vec3 r) {
  float a = abs(r.x);
  vec3 cold = vec3(.60,.87,1.);
  vec3 warm = vec3(1.,.67,.56);
  vec3 c = vec3(.008,.015,.04);
  c += 1.5*cold*boxLight(a - .56 + .26*r.y,.105);
  c += 1.4*strip*boxLight(r.x-.82-.08*r.y,.11);
  c += (cold+warm)*smoothstep(.55,.85,r.y);
  c += boxLight(r.y+.68,.04) * (1.8 + .8*r.x) * warm;
  c += boxLight(r.y+.78,.013)*warm;
  c += mix(warm,cold,.5+.5*r.x)*1.22*boxLight(r.z-.17,.18);
  return c;
}
vec4 trace(vec2 xy, float aa) {
  vec3 rd = local(normalize(vec3(xy,-6.)));
  vec3 ro = local(vec3(0.,0.,6.));
  float t = 4.55, nearest = 2.;
  vec3 p = ro;
  for (int i=0; i<72; i++) {
    vec3 hit = ro + rd*t;
    float d = surface(hit);
    if (d < nearest) { p = hit; nearest = d; }
    if (d<aa*.05 || t>7.5) break;
    t += d;
  }
  if (nearest>aa) return vec4(0.);
  vec2 e = vec2(max(.0002,aa*.22),.0);
  vec3 n = normalize(vec3(surface(p + e.xyy)-surface(p-e.xyy),
                          surface(p + e.yxy)-surface(p-e.yxy),
                          surface(p + e.yyx)-surface(p-e.yyx)));
  float fresnel = pow(1.-clamp(dot(n,-rd),0.,1.), 4.);
  vec3 r = world(reflect(rd, n));
  vec3 shine = lights(r);
  float key = .63 + .4*dot(world(n),normalize(vec3(-.5,1.,2.)));
  float band = p.x-.44*p.y - tilt.w;
  float gloss = exp(-band*band*11.) + .4*exp(-pow(abs(band-.46)*15.,2.));
  vec3 dye = mix(dyeLow,dyeHigh,clamp(.52+.28*(p.x+p.y),0.,1.));
  vec3 c = dye*key;
  float side = 1.-smoothstep(.07,.15,abs(p.z));
  c = mix(c,accent*.14,side*.65);
  c += (.10+ .63*fresnel + .32*side)*shine;
  float track = 1.-smoothstep(.003,.009,abs(abs(p.z)-.077));
  c += track*(accent + shine*.5);
  c += pow(max(0.,1.-abs(n.z)),.75) * accent*.22;
  if (p.z>.1) {
    c += vec3(.23,.27,.32)*gloss + .05*exp(-8.*max(.0,-squircle(p.xy)));
    vec2 s = abs(p.xy);
    float reticle = length(vec2(min(s.x,s.y),max(.0,max(s.x,s.y)-.25)))-.019;
    c = mix(c,vec3(1.),.52*smoothstep(-aa,aa,-reticle));
    c *= 1.-.22*exp(-max(.0,marks(p.xy+vec2(-.007,.023)))*45.);
    c *= 1.-.31*exp(-max(.0,marks(p.xy))*90.);
    vec3 porcelain = vec3(.98,.99,1.)*max(.55,key) + (.13+fresnel*.42)*shine + .11*gloss;
    c = mix(c,porcelain,smoothstep(-aa,aa,blue(p)-white(p)));
  }
  float a = pose.w*(1.-smoothstep(.05*aa,aa,nearest));
  return vec4(clamp(c,0.,1.)*a,a);
}
uniform float framing;
void main() {
  vec2 xy = (uv-.5)*2.*framing;
  float aa = fwidth(xy.y);
  pixel = vec4(0.);
  vec2 offset = aa*vec2(.375,.125);
  for (int i=0; i<4; i++) { pixel += .25*trace(xy+offset, aa*.5); offset = vec2(offset.y,-offset.x); }
}
