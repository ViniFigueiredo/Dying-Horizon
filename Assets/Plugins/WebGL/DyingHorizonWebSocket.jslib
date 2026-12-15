mergeInto(LibraryManager.library, {
  DH_WsConnect: function (urlPtr) {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge) {
      bridge = {
        ws: null,
        state: 0,
        lastError: "",
        queue: [],
        maxQueue: 256
      };
      root.__dhWsBridge = bridge;
    }

    // Decode UTF-8 URL safely from WASM heap
    var url = "";
    if (typeof UTF8ToString === "function") {
      url = UTF8ToString(urlPtr);
    } else if (urlPtr) {
      var end = urlPtr;
      while (HEAPU8[end] !== 0) end++;
      url = new TextDecoder("utf-8").decode(HEAPU8.subarray(urlPtr, end));
    }

    // Cleanly detach and close any existing socket before opening a new one
    if (bridge.ws) {
      try {
        bridge.ws.onopen = null;
        bridge.ws.onmessage = null;
        bridge.ws.onerror = null;
        bridge.ws.onclose = null;
        if (bridge.ws.readyState === 0 || bridge.ws.readyState === 1) {
          bridge.ws.close(1000, "Reconnect");
        }
      } catch (e) {}
      bridge.ws = null;
    }

    bridge.queue.length = 0;
    bridge.lastError = "";
    bridge.state = 1; // Connecting

    try {
      var ws = new WebSocket(url);
      ws.binaryType = "arraybuffer";
      bridge.ws = ws;

      ws.onopen = function () {
        if (bridge.ws !== ws) return;
        bridge.state = 2; // Open
        bridge.lastError = "";
      };

      ws.onmessage = function (ev) {
        if (bridge.ws !== ws) return;
        var data = ev.data;
        if (data && (data instanceof ArrayBuffer || Object.prototype.toString.call(data) === "[object ArrayBuffer]")) {
          if (bridge.queue.length >= bridge.maxQueue) {
            bridge.queue.shift();
          }
          bridge.queue.push(new Uint8Array(data));
        } else if (typeof Blob !== "undefined" && data instanceof Blob) {
          data.arrayBuffer().then(function (buf) {
            if (bridge.ws !== ws) return;
            if (bridge.queue.length >= bridge.maxQueue) {
              bridge.queue.shift();
            }
            bridge.queue.push(new Uint8Array(buf));
          });
        }
      };

      ws.onerror = function () {
        if (bridge.ws !== ws) return;
        bridge.lastError = "WebSocket connection error (" + url + ")";
        bridge.state = 4; // Error
      };

      ws.onclose = function (ev) {
        if (bridge.ws !== ws) return;
        bridge.ws = null;
        if (bridge.state !== 4) {
          if (ev && !ev.wasClean && ev.code !== 1000 && ev.code !== 1001) {
            bridge.lastError = "WebSocket closed unexpectedly (code " + ev.code + ")";
          }
          bridge.state = 0; // Disconnected
        }
      };

      return 1;
    } catch (err) {
      bridge.ws = null;
      bridge.state = 4; // Error
      bridge.lastError = err && err.message ? String(err.message) : "Failed to construct WebSocket";
      return 0;
    }
  },

  DH_WsSend: function (dataPtr, length) {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge || !bridge.ws || bridge.ws.readyState !== 1 || length <= 0) {
      return 0;
    }

    try {
      var view =
        typeof SharedArrayBuffer !== "undefined" && HEAPU8.buffer instanceof SharedArrayBuffer
          ? HEAPU8.slice(dataPtr, dataPtr + length)
          : HEAPU8.subarray(dataPtr, dataPtr + length);
      bridge.ws.send(view);
      return 1;
    } catch (err) {
      bridge.lastError = err && err.message ? String(err.message) : "WebSocket send failed";
      bridge.state = 4;
      return 0;
    }
  },

  DH_WsClose: function () {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge) return;

    var ws = bridge.ws;
    bridge.ws = null;
    bridge.queue.length = 0;
    bridge.state = 0;

    if (ws) {
      try {
        ws.onopen = null;
        ws.onmessage = null;
        ws.onerror = null;
        ws.onclose = null;
        if (ws.readyState === 0 || ws.readyState === 1) {
          ws.close(1000, "Client disconnect");
        }
      } catch (e) {}
    }
  },

  DH_WsGetState: function () {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge) return 0;
    if (bridge.state === 4) return 4;

    if (bridge.ws) {
      var rs = bridge.ws.readyState;
      if (rs === 0) return 1; // Connecting
      if (rs === 1) return 2; // Open
      if (rs === 2) return 3; // Closing
    }

    return bridge.state | 0;
  },

  DH_WsGetLastError: function (destPtr, maxLen) {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    var msg = bridge && bridge.lastError ? String(bridge.lastError) : "";
    if (!destPtr || maxLen <= 0) return 0;
    if (!msg) {
      HEAPU8[destPtr] = 0;
      return 0;
    }

    var bytes = new TextEncoder().encode(msg);
    var copyLen = Math.min(bytes.length, maxLen - 1);
    HEAPU8.set(bytes.subarray(0, copyLen), destPtr);
    HEAPU8[destPtr + copyLen] = 0;
    return copyLen;
  },

  DH_WsPeekNextPacketSize: function () {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge || bridge.queue.length === 0) return 0;
    return bridge.queue[0].byteLength | 0;
  },

  DH_WsDequeuePacket: function (destPtr, maxLen) {
    var root = typeof window !== "undefined" ? window : globalThis;
    var bridge = root.__dhWsBridge;
    if (!bridge || bridge.queue.length === 0 || !destPtr || maxLen <= 0) {
      return 0;
    }

    var frame = bridge.queue.shift();
    if (!frame || frame.byteLength === 0) return 0;

    var copyLen = Math.min(frame.byteLength, maxLen);
    HEAPU8.set(frame.subarray(0, copyLen), destPtr);
    return copyLen | 0;
  },

  DH_GetAutoServerUrl: function (destPtr, maxLen) {
    if (!destPtr || maxLen <= 0) return 0;
    var root = typeof window !== "undefined" ? window : globalThis;
    var url = "";

    try {
      if (root.location && root.location.search) {
        var params = new URLSearchParams(root.location.search);
        var qServer = params.get("server") || params.get("serverUrl");
        if (qServer && qServer.trim()) {
          url = qServer.trim();
        }
      }
    } catch (e) {}

    if (!url && root.DH_CONFIG && typeof root.DH_CONFIG.serverUrl === "string" && root.DH_CONFIG.serverUrl.trim()) {
      url = root.DH_CONFIG.serverUrl.trim();
    }

    if (!url && root.location && root.location.host) {
      var proto = root.location.protocol === "https:" ? "wss://" : "ws://";
      url = proto + root.location.host + "/ws";
    }

    if (!url) {
      url = "ws://127.0.0.1:8080/ws";
    }

    var bytes = new TextEncoder().encode(url);
    var copyLen = Math.min(bytes.length, maxLen - 1);
    HEAPU8.set(bytes.subarray(0, copyLen), destPtr);
    HEAPU8[destPtr + copyLen] = 0;
    return copyLen;
  },

  DH_GetAutoPlayerName: function (destPtr, maxLen) {
    if (!destPtr || maxLen <= 0) return 0;
    var root = typeof window !== "undefined" ? window : globalThis;
    var name = "";

    try {
      if (root.location && root.location.search) {
        var params = new URLSearchParams(root.location.search);
        var qName = params.get("name") || params.get("playerName");
        if (qName && qName.trim()) {
          name = qName.trim();
        }
      }
    } catch (e) {}

    if (!name) {
      try {
        var saved = root.localStorage && root.localStorage.getItem("dh_player_name");
        if (saved && saved.trim()) {
          name = saved.trim();
        }
      } catch (e) {}
    }

    if (!name) {
      HEAPU8[destPtr] = 0;
      return 0;
    }

    var bytes = new TextEncoder().encode(name);
    var copyLen = Math.min(bytes.length, maxLen - 1);
    HEAPU8.set(bytes.subarray(0, copyLen), destPtr);
    HEAPU8[destPtr + copyLen] = 0;
    return copyLen;
  },

  DH_GetMobileInputState: function (outFloatsPtr) {
    if (!outFloatsPtr) return 0;
    var root = typeof window !== "undefined" ? window : globalThis;
    var inp = root.__dhMobileInput;
    var idx = outFloatsPtr >> 2;

    if (!inp) {
      HEAPF32[idx] = 0;
      HEAPF32[idx + 1] = 0;
      HEAPF32[idx + 2] = 0;
      HEAPF32[idx + 3] = 0;
      HEAPF32[idx + 4] = 0;
      HEAPF32[idx + 5] = -2;
      HEAPF32[idx + 6] = 0;
      HEAPF32[idx + 7] = 0;
      return 0;
    }

    var flagsMask = (inp.heldFlags | 0) | (inp.latchedFlags | 0);
    var reqSlot = typeof inp.requestedWeaponSlot === "number" ? inp.requestedWeaponSlot : -2;
    var quickUse = typeof inp.quickUseSlot === "number" ? (inp.quickUseSlot | 0) : 0;

    HEAPF32[idx] = inp.moveX || 0;
    HEAPF32[idx + 1] = inp.moveY || 0;
    HEAPF32[idx + 2] = inp.aimX || 0;
    HEAPF32[idx + 3] = inp.aimY || 0;
    HEAPF32[idx + 4] = flagsMask;
    HEAPF32[idx + 5] = reqSlot;
    HEAPF32[idx + 6] = inp.isMobile ? 1 : 0;
    HEAPF32[idx + 7] = quickUse;

    // Clear one-shot latches after Unity consumes them so fast taps are never missed or repeated
    inp.latchedFlags = 0;
    inp.requestedWeaponSlot = -2;
    inp.quickUseSlot = 0;
    return 1;
  },

  DH_SetHudContext: function (isDead, activeWeaponSlot, onlinePlayers, isBleeding, bandageCount) {
    var root = typeof window !== "undefined" ? window : globalThis;
    var ctx = root.__dhHudContext;
    var deadBool = !!isDead;
    var slotInt = activeWeaponSlot | 0;
    var onlineInt = onlinePlayers | 0;
    var bleedBool = !!isBleeding;
    var bndInt = bandageCount | 0;

    if (
      ctx &&
      ctx.isDead === deadBool &&
      ctx.activeWeaponSlot === slotInt &&
      ctx.onlinePlayers === onlineInt &&
      ctx.isBleeding === bleedBool &&
      ctx.bandageCount === bndInt
    ) {
      return;
    }

    root.__dhHudContext = {
      isDead: deadBool,
      activeWeaponSlot: slotInt,
      onlinePlayers: onlineInt,
      isBleeding: bleedBool,
      bandageCount: bndInt
    };

    if (typeof root.__dhOnHudContextUpdate === "function") {
      try {
        root.__dhOnHudContextUpdate(root.__dhHudContext);
      } catch (e) {}
    }
  }
});
