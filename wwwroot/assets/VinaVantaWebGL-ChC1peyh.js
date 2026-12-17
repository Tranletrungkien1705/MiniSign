import{r as U,j as N}from"./index-Dg2ztKrV.js";const V=`
attribute vec2 a_pos;
varying vec2 v_uv;
void main() {
  v_uv = a_pos * 0.5 + 0.5;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}
`,j=`
precision mediump float;
varying vec2 v_uv;
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform float u_contained;

void main() {
  vec2 uv = (gl_FragCoord.xy / max(u_res, vec2(1.0)));
  vec2 p = (uv - 0.5) * vec2(u_res.x / max(u_res.y, 1.0), 1.0);
  vec2 m = (u_mouse - 0.5) * 0.35;
  float t = u_time * 0.42;

  float w1 = sin(p.x * 4.5 + t + m.x * 4.0) * cos(p.y * 3.8 - t * 0.8 + m.y * 3.0);
  float w2 = sin(p.x * 8.0 - t * 1.1 + p.y * 4.0) * 0.5;
  float h = (w1 + w2) * 0.35 + (1.0 - uv.y) * 0.65;

  float ridge = smoothstep(0.45, 0.92, h);
  float spec = pow(max(0.0, 1.0 - abs(sin((p.x + p.y * 0.6) * 6.0 + w1 * 2.2 - t))), 8.0);

  if (u_contained > 0.5) {
    vec3 darkBase = vec3(0.015, 0.24, 0.14);
    vec3 brightEmerald = vec3(0.07, 0.62, 0.42);
    vec3 col = mix(darkBase, brightEmerald, ridge * 0.6 + spec * 0.32);
    gl_FragColor = vec4(col, 0.58);
  } else {
    vec3 bg = vec3(0.953, 0.965, 0.961);
    vec3 waveTint = vec3(0.06, 0.65, 0.45);
    float alpha = clamp(ridge * 0.14 + spec * 0.12, 0.02, 0.22);
    gl_FragColor = vec4(mix(bg, waveTint, 0.72), alpha);
  }
}
`,H=`
precision mediump float;
varying vec2 v_uv;
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform float u_contained;

void main() {
  vec2 uv = gl_FragCoord.xy / max(u_res, vec2(1.0));
  vec2 p = (uv - 0.5) * vec2(u_res.x / max(u_res.y, 1.0), 1.0);
  vec2 center = (u_mouse - 0.5) * 0.35;
  float d = length(p - center);
  float a = atan(p.y - center.y, p.x - center.x);
  float t = u_time * 0.55;

  float ring1 = smoothstep(0.14, 0.0, abs(d - (0.34 + 0.04 * sin(a * 3.0 + t))));
  float ring2 = smoothstep(0.24, 0.0, abs(d - (0.52 + 0.05 * cos(a * 2.0 - t * 0.7))));
  float glow = exp(-d * 3.2) * (0.55 + 0.25 * sin(t + a * 2.0));

  vec3 c1 = vec3(0.0, 0.44, 0.24);
  vec3 c2 = vec3(0.06, 0.72, 0.51);
  vec3 c3 = vec3(0.22, 0.74, 0.97);
  vec3 mixCol = mix(c1, mix(c2, c3, 0.5 + 0.5 * sin(a + t)), clamp(ring2 + glow, 0.0, 1.0));

  if (u_contained > 0.5) {
    gl_FragColor = vec4(mixCol, clamp(ring1 * 0.55 + ring2 * 0.4 + glow * 0.45, 0.1, 0.68));
  } else {
    gl_FragColor = vec4(mixCol, clamp(ring1 * 0.16 + ring2 * 0.13 + glow * 0.12, 0.02, 0.24));
  }
}
`;function I(o,c,v){const t=o.createShader(c);return t?(o.shaderSource(t,v),o.compileShader(t),o.getShaderParameter(t,o.COMPILE_STATUS)?t:(o.deleteShader(t),null)):null}function q(o,c){const v=I(o,o.VERTEX_SHADER,V),t=I(o,o.FRAGMENT_SHADER,c);if(!v||!t)return null;const a=o.createProgram();return a?(o.attachShader(a,v),o.attachShader(a,t),o.linkProgram(a),o.getProgramParameter(a,o.LINK_STATUS)?a:(o.deleteProgram(a),null)):null}function O({preset:o="vanta-waves",contained:c=!1}){const v=U.useRef(null);return U.useEffect(()=>{const t=v.current;if(!t)return;let a=0,w=!0;const i={x:.5,y:.5,tx:.5,ty:.5},S=performance.now(),h=()=>{const n=t.parentElement,r=Math.max(1,c&&n?n.clientWidth:window.innerWidth),u=Math.max(1,c&&n?n.clientHeight:window.innerHeight),f=Math.min(window.devicePixelRatio||1,1.5);return t.width=Math.floor(r*f),t.height=Math.floor(u*f),{w:r,h:u,dpr:f}},R=n=>{const r=t.getBoundingClientRect();r.width<=0||r.height<=0||(i.tx=Math.max(0,Math.min(1,(n.clientX-r.left)/r.width)),i.ty=Math.max(0,Math.min(1,1-(n.clientY-r.top)/r.height)))};window.addEventListener("pointermove",R,{passive:!0}),window.addEventListener("resize",h,{passive:!0});const e=o==="vanta-net"?null:t.getContext("webgl",{alpha:!0,antialias:!1,powerPreference:"low-power"})||t.getContext("experimental-webgl");if(e){const n=q(e,o==="vanta-halo"?H:j);if(n){const r=e.createBuffer();e.bindBuffer(e.ARRAY_BUFFER,r),e.bufferData(e.ARRAY_BUFFER,new Float32Array([-1,-1,1,-1,-1,1,1,1]),e.STATIC_DRAW);const u=e.getAttribLocation(n,"a_pos");e.enableVertexAttribArray(u),e.vertexAttribPointer(u,2,e.FLOAT,!1,0,0);const f=e.getUniformLocation(n,"u_time"),M=e.getUniformLocation(n,"u_res"),E=e.getUniformLocation(n,"u_mouse"),b=e.getUniformLocation(n,"u_contained");h();let g=0;const _=p=>{w&&(a=window.requestAnimationFrame(_),!(document.hidden||p-g<33)&&(g=p,i.x+=(i.tx-i.x)*.08,i.y+=(i.ty-i.y)*.08,e.viewport(0,0,t.width,t.height),e.useProgram(n),e.uniform1f(f,(p-S)*.001),e.uniform2f(M,t.width,t.height),e.uniform2f(E,i.x,i.y),e.uniform1f(b,c?1:0),e.drawArrays(e.TRIANGLE_STRIP,0,4)))};return a=window.requestAnimationFrame(_),()=>{w=!1,a&&window.cancelAnimationFrame(a),window.removeEventListener("pointermove",R),window.removeEventListener("resize",h);try{e.deleteBuffer(r),e.deleteProgram(n)}catch{}}}}const m=t.getContext("2d");if(!m)return()=>{w=!1,window.removeEventListener("pointermove",R),window.removeEventListener("resize",h)};const{w:W}=h(),C=W<=640?28:c?34:46,k=Array.from({length:C},(n,r)=>({x:(Math.sin(r*12.9898)*.5+.5-.5)*2.1,y:(Math.cos(r*78.233)*.5+.5-.5)*1.4,z:(r/C-.5)*1.8,phase:r*.7}));let L=0;const T=n=>{if(!w||(a=window.requestAnimationFrame(T),document.hidden||n-L<33))return;L=n;const{w:r,h:u,dpr:f}={w:t.width/Math.min(window.devicePixelRatio||1,1.5),h:t.height/Math.min(window.devicePixelRatio||1,1.5),dpr:Math.min(window.devicePixelRatio||1,1.5)};m.setTransform(f,0,0,f,0,0),m.clearRect(0,0,r,u),i.x+=(i.tx-i.x)*.06,i.y+=(i.ty-i.y)*.06;const M=(n-S)*5e-4,E=M+(i.x-.5)*.7,b=(i.y-.5)*.4,g=Math.cos(E),_=Math.sin(E),p=Math.cos(b),z=Math.sin(b),x=[];for(const s of k){const l=s.y+Math.sin(M*2+s.phase)*.08,y=s.x*g-s.z*_,d=s.x*_+s.z*g,P=l*p-d*z,F=l*z+d*p+2.6,A=(c?260:420)/Math.max(.6,F);x.push({sx:r*.5+y*A,sy:u*.5+P*A,z:F})}const B=c?"52, 211, 153":"0, 112, 60",D=c?115:175;for(let s=0;s<x.length;s++){const l=x[s];for(let y=s+1;y<x.length;y++){const d=x[y],P=l.sx-d.sx,F=l.sy-d.sy,A=Math.hypot(P,F);if(A<D){const G=(1-A/D)*(c?.45:.24);m.strokeStyle=`rgba(${B}, ${G.toFixed(3)})`,m.lineWidth=1,m.beginPath(),m.moveTo(l.sx,l.sy),m.lineTo(d.sx,d.sy),m.stroke()}}}for(const s of x){const l=Math.max(1.4,Math.min(3.5,6/s.z));m.fillStyle=`rgba(${B}, ${c?.72:.36})`,m.beginPath(),m.arc(s.sx,s.sy,l,0,Math.PI*2),m.fill()}};return a=window.requestAnimationFrame(T),()=>{w=!1,a&&window.cancelAnimationFrame(a),window.removeEventListener("pointermove",R),window.removeEventListener("resize",h)}},[o,c]),N.jsx("canvas",{ref:v,className:"vefx-backdrop-canvas","aria-hidden":"true"})}export{O as default};
