(function () {
  function makeRenderer(canvas) {
    const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false });
    if (!gl) return makeCanvasRenderer(canvas);

    function shader(type, source) {
      const code = gl.createShader(type);
      gl.shaderSource(code, source);
      gl.compileShader(code);
      if (!gl.getShaderParameter(code, gl.COMPILE_STATUS)) throw new Error('Não foi possível preparar a imagem do player.');
      return code;
    }
    const vertex = shader(gl.VERTEX_SHADER, '#version 300 es\n' +
      'out vec2 uv; void main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2); uv=vec2(p.x,1.0-p.y); gl_Position=vec4(p*2.0-1.0,0.0,1.0); }');
    const fragment = shader(gl.FRAGMENT_SHADER, '#version 300 es\n' +
      'precision highp float; in vec2 uv; out vec4 color; uniform sampler2D Y; uniform sampler2D U; uniform sampler2D V; uniform bool hd;' +
      'void main(){ float y=(texture(Y,uv).r-0.0627451)*1.16438; float u=texture(U,uv).r-0.50196; float v=texture(V,uv).r-0.50196;' +
      'vec3 c=hd?vec3(y+1.79274*v,y-.21325*u-.53291*v,y+2.11240*u):vec3(y+1.59603*v,y-.39176*u-.81297*v,y+2.01723*u); color=vec4(c,1.0); }');
    const program = gl.createProgram();
    gl.attachShader(program, vertex);
    gl.attachShader(program, fragment);
    gl.linkProgram(program);
    gl.deleteShader(vertex);
    gl.deleteShader(fragment);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error('Não foi possível preparar a imagem do player.');

    gl.useProgram(program);
    const colors = gl.getUniformLocation(program, 'hd');
    const textures = ['Y', 'U', 'V'].map((name, index) => {
      const texture = gl.createTexture();
      gl.activeTexture(gl.TEXTURE0 + index);
      gl.bindTexture(gl.TEXTURE_2D, texture);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.uniform1i(gl.getUniformLocation(program, name), index);
      return texture;
    });
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    let previousWidth = 0, previousHeight = 0;
    return (data, frame) => {
      const { width, height, yPitch, uvPitch, yLines, uvLines } = frame;
      const resized = width !== previousWidth || height !== previousHeight;
      if (resized) {
        canvas.width = previousWidth = width;
        canvas.height = previousHeight = height;
        gl.viewport(0, 0, width, height);
        gl.uniform1i(colors, width >= 1280 ? 1 : 0);
      }
      const ySize = yPitch * yLines, uvSize = uvPitch * uvLines;
      textures.forEach((texture, i) => {
        const primary = i === 0;
        const offset = primary ? 0 : ySize + (i - 1) * uvSize;
        const w = primary ? width : width / 2, h = primary ? height : height / 2;
        gl.activeTexture(gl.TEXTURE0 + i);
        gl.bindTexture(gl.TEXTURE_2D, texture);
        gl.pixelStorei(gl.UNPACK_ROW_LENGTH, primary ? yPitch : uvPitch);
        if (resized) gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, w, h, 0, gl.RED, gl.UNSIGNED_BYTE, data, offset);
        else gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, w, h, gl.RED, gl.UNSIGNED_BYTE, data, offset);
      });
      gl.drawArrays(gl.TRIANGLES, 0, 3);
    };
  }

  function makeCanvasRenderer(canvas) {
    const context = canvas.getContext('2d', { alpha: false });
    if (!context) throw new Error('A imagem do player não está disponível neste navegador.');
    let image;
    return (data, frame) => {
      const { width, height, yPitch, uvPitch, yLines, uvLines } = frame;
      if (!image || image.width !== width || image.height !== height) {
        canvas.width = width;
        canvas.height = height;
        image = context.createImageData(width, height);
      }
      const output = image.data, ySize = yPitch * yLines, uvSize = uvPitch * uvLines;
      for (let row = 0, offset = 0; row < height; row++) {
        const chromaRow = (row >> 1) * uvPitch;
        for (let column = 0; column < width; column++, offset += 4) {
          const y = (data[row * yPitch + column] - 16) * 1.164;
          const uv = chromaRow + (column >> 1);
          const u = data[ySize + uv] - 128, v = data[ySize + uvSize + uv] - 128;
          output[offset] = y + 1.596 * v;
          output[offset + 1] = y - .392 * u - .813 * v;
          output[offset + 2] = y + 2.017 * u;
          output[offset + 3] = 255;
        }
      }
      context.putImageData(image, 0, 0);
    };
  }

  async function stream(session, draw, signal) {
    const response = await request('/api/player/frames/' + session, { signal });
    const reader = response.body.getReader();
    const header = new Uint8Array(24);
    const view = new DataView(header.buffer);
    let metadata, pixels, filled = 0;
    try {
      while (!signal.aborted) {
        const { done, value } = await reader.read();
        if (done) return;
        for (let offset = 0; offset < value.length;) {
          const target = metadata ? pixels : header;
          const take = Math.min(target.length - filled, value.length - offset);
          target.set(value.subarray(offset, offset + take), filled);
          offset += take;
          filled += take;
          if (filled < target.length) continue;
          filled = 0;
          if (metadata) {
            draw(pixels, metadata);
            metadata = null;
            continue;
          }
          const [width, height, yPitch, uvPitch, yLines, uvLines] = Array.from({length: 6}, (_, i) => view.getUint32(i * 4, true));
          if (!width || !height || width % 2 || height % 2 || width > 1920 || height > 1080 ||
            yPitch < width || yPitch > 1920 || uvPitch < width / 2 || uvPitch > 960 ||
            yLines < height || yLines > 1088 || uvLines < height / 2 || uvLines > 544)
            throw new Error('O player recebeu um quadro de vídeo inválido.');
          const length = yPitch * yLines + 2 * uvPitch * uvLines;
          if (!pixels || pixels.length !== length) pixels = new Uint8Array(length);
          metadata = { width, height, yPitch, uvPitch, yLines, uvLines };
        }
      }
    } finally {
      await reader.cancel().catch(() => {});
      reader.releaseLock();
    }
  }

  window.CinevoFrames = { makeRenderer, stream };
})();
