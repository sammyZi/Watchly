// What a Nuvio plugin finds in its JavaScript world besides the language: timers, fetch, URL, cheerio, require.
// From NuvioMobile's JsBindings.kt (https://github.com/NuvioMedia/NuvioMobile, GPL-3.0). The __ functions are PluginRuntime.kt's.
// QuickJS has no event loop or native timers. Back timers with a
// coroutine delay so callbacks run asynchronously without blocking a worker.
var __plugin_timer_id = 0;
var __plugin_timers = Object.create(null);
function __plugin_delay_value(value, interval) {
    var duration = Number(value);
    if (!isFinite(duration) || duration < 0) duration = 0;
    duration = Math.min(Math.floor(duration), 60000);
    return interval && duration < 1 ? 1 : duration;
}
function __plugin_report_timer_error(error) {
    try { console.error('[PluginRuntime] Timer callback failed:', error); } catch (e) {}
}
if (typeof globalThis.setTimeout === 'undefined') {
    globalThis.setTimeout = function(callback, delay) {
        if (typeof callback !== 'function') throw new TypeError('Timer callback must be a function');
        var id = ++__plugin_timer_id;
        var args = Array.prototype.slice.call(arguments, 2);
        __plugin_timers[id] = true;
        __plugin_sleep(__plugin_delay_value(delay, false)).then(function() {
            if (!__plugin_timers[id]) return;
            delete __plugin_timers[id];
            try { callback.apply(globalThis, args); } catch (error) { __plugin_report_timer_error(error); }
        }, function(error) {
            delete __plugin_timers[id];
            __plugin_report_timer_error(error);
        });
        return id;
    };
}
if (typeof globalThis.clearTimeout === 'undefined') {
    globalThis.clearTimeout = function(id) { delete __plugin_timers[id]; };
}
if (typeof globalThis.setInterval === 'undefined') {
    globalThis.setInterval = function(callback, delay) {
        if (typeof callback !== 'function') throw new TypeError('Timer callback must be a function');
        var id = ++__plugin_timer_id;
        var duration = __plugin_delay_value(delay, true);
        var args = Array.prototype.slice.call(arguments, 2);
        __plugin_timers[id] = true;
        function tick() {
            __plugin_sleep(duration).then(function() {
                if (!__plugin_timers[id]) return;
                try { callback.apply(globalThis, args); } catch (error) { __plugin_report_timer_error(error); }
                if (__plugin_timers[id]) tick();
            }, function(error) {
                delete __plugin_timers[id];
                __plugin_report_timer_error(error);
            });
        }
        tick();
        return id;
    };
}
if (typeof globalThis.clearInterval === 'undefined') {
    globalThis.clearInterval = function(id) { delete __plugin_timers[id]; };
}

function __normalize_fetch_headers(headers) {
    var out = {};
    if (!headers) return out;
    if (typeof headers.forEach === 'function') {
        headers.forEach(function(value, key) { out[key] = String(value); });
        return out;
    }
    if (Array.isArray(headers)) {
        headers.forEach(function(pair) {
            if (pair && pair.length >= 2) out[pair[0]] = String(pair[1]);
        });
        return out;
    }
    Object.keys(headers).forEach(function(key) { out[key] = String(headers[key]); });
    return out;
}

function __fetch_bytes_to_base64(bytes) {
    var chars = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';
    var out = '';
    for (var i = 0; i < bytes.length; i += 3) {
        var a = bytes[i];
        var hasB = i + 1 < bytes.length;
        var hasC = i + 2 < bytes.length;
        var b = hasB ? bytes[i + 1] : 0;
        var c = hasC ? bytes[i + 2] : 0;
        out += chars.charAt(a >> 2);
        out += chars.charAt(((a & 3) << 4) | (b >> 4));
        out += hasB ? chars.charAt(((b & 15) << 2) | (c >> 6)) : '=';
        out += hasC ? chars.charAt(c & 63) : '=';
    }
    return out;
}

function __fetch_base64_to_bytes(value) {
    var binary = atob(value || '');
    var bytes = new Uint8Array(binary.length);
    for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
}

function __normalize_fetch_body(body) {
    if (body === undefined || body === null) return { kind: 'none', value: '' };
    if (typeof body === 'string') return { kind: 'text', value: body };

    var bytes = null;
    if (typeof ArrayBuffer !== 'undefined' && body instanceof ArrayBuffer) {
        bytes = new Uint8Array(body);
    } else if (typeof ArrayBuffer !== 'undefined' &&
               typeof ArrayBuffer.isView === 'function' && ArrayBuffer.isView(body)) {
        bytes = new Uint8Array(body.buffer, body.byteOffset, body.byteLength);
    }
    if (bytes !== null) {
        return { kind: 'base64', value: __fetch_bytes_to_base64(bytes) };
    }
    return { kind: 'text', value: String(body) };
}

var fetch = async function(url, options) {
    options = options || {};
    var method = (options.method || 'GET').toUpperCase();
    var headers = __normalize_fetch_headers(options.headers);
    var body = __normalize_fetch_body(options.body);
    var followRedirects = options.redirect !== 'manual';
    var result = await __native_fetch(url, method, JSON.stringify(headers), body.kind, body.value, followRedirects);
    var parsed = JSON.parse(result);
    return {
        ok: parsed.ok,
        status: parsed.status,
        statusText: parsed.statusText,
        url: parsed.url,
        headers: {
            get: function(name) {
                return parsed.headers[name.toLowerCase()] || null;
            }
        },
        arrayBuffer: function() {
            var copy = __fetch_base64_to_bytes(parsed.bodyBase64);
            return Promise.resolve(copy.buffer);
        },
        text: function() { return Promise.resolve(parsed.body); },
        json: function() {
            try {
                if (parsed.body === null || parsed.body === undefined || parsed.body === '') {
                    return Promise.resolve(null);
                }
                return Promise.resolve(JSON.parse(parsed.body));
            } catch (e) {
                return Promise.resolve(null);
            }
        }
    };
};

if (typeof AbortSignal === 'undefined') {
    var AbortSignal = function() { this.aborted = false; this.reason = undefined; this._listeners = []; };
    AbortSignal.prototype.addEventListener = function(type, listener) {
        if (type !== 'abort' || typeof listener !== 'function') return;
        this._listeners.push(listener);
    };
    AbortSignal.prototype.removeEventListener = function(type, listener) {
        if (type !== 'abort') return;
        this._listeners = this._listeners.filter(function(l) { return l !== listener; });
    };
    AbortSignal.prototype.dispatchEvent = function(event) {
        if (!event || event.type !== 'abort') return true;
        for (var i = 0; i < this._listeners.length; i++) {
            try { this._listeners[i].call(this, event); } catch (e) {}
        }
        return true;
    };
    globalThis.AbortSignal = AbortSignal;
}

if (typeof AbortController === 'undefined') {
    var AbortController = function() { this.signal = new AbortSignal(); };
    AbortController.prototype.abort = function(reason) {
        if (this.signal.aborted) return;
        this.signal.aborted = true;
        this.signal.reason = reason;
        this.signal.dispatchEvent({ type: 'abort' });
    };
    globalThis.AbortController = AbortController;
}

if (typeof atob === 'undefined') {
    globalThis.atob = function(input) {
        var chars = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=';
        var str = String(input).replace(/=+$/, '');
        if (str.length % 4 === 1) throw new Error('InvalidCharacterError');
        var output = '';
        var bc = 0, bs, buffer, idx = 0;
        while ((buffer = str.charAt(idx++))) {
            buffer = chars.indexOf(buffer);
            if (buffer === -1) continue;
            bs = bc % 4 ? bs * 64 + buffer : buffer;
            if (bc++ % 4) output += String.fromCharCode(255 & (bs >> ((-2 * bc) & 6)));
        }
        return output;
    };
}

if (typeof btoa === 'undefined') {
    globalThis.btoa = function(input) {
        var chars = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=';
        var str = String(input);
        var output = '';
        for (var block, charCode, idx = 0, map = chars;
             str.charAt(idx | 0) || (map = '=', idx % 1);
             output += map.charAt(63 & (block >> (8 - (idx % 1) * 8)))) {
            charCode = str.charCodeAt(idx += 3 / 4);
            if (charCode > 0xFF) throw new Error('InvalidCharacterError');
            block = (block << 8) | charCode;
        }
        return output;
    };
}

var __native_parse_url = typeof __parse_url !== 'undefined' ? __parse_url : function(u) { return JSON.stringify({ protocol: '', host: '', hostname: '', port: '', pathname: '/', search: '', hash: '' }); };
var URL = function(urlString, base) {
    var fullUrl = urlString;
    if (base && !/^https?:\/\//i.test(urlString)) {
        var b = typeof base === 'string' ? base : base.href;
        if (urlString.charAt(0) === '/') {
            var m = b.match(/^(https?:\/\/[^\/]+)/);
            fullUrl = m ? m[1] + urlString : urlString;
        } else {
            fullUrl = b.replace(/\/[^\/]*$/, '/') + urlString;
        }
    }
    var parsed = __native_parse_url(fullUrl);
    var data = JSON.parse(parsed);
    this.href = fullUrl;
    this.protocol = data.protocol;
    this.host = data.host;
    this.hostname = data.hostname;
    this.port = data.port;
    this.pathname = data.pathname;
    this.search = data.search;
    this.hash = data.hash;
    this.origin = data.protocol + '//' + data.host;
    this.searchParams = new URLSearchParams(data.search || '');
};
URL.prototype.toString = function() { return this.href; };

var URLSearchParams = function(init) {
    this._params = {};
    var self = this;
    if (init && typeof init === 'object' && !Array.isArray(init)) {
        Object.keys(init).forEach(function(key) { self._params[key] = String(init[key]); });
    } else if (typeof init === 'string') {
        init.replace(/^\?/, '').split('&').forEach(function(pair) {
            var parts = pair.split('=');
            if (parts[0]) self._params[decodeURIComponent(parts[0])] = decodeURIComponent(parts[1] || '');
        });
    }
};
URLSearchParams.prototype.toString = function() {
    var self = this;
    return Object.keys(this._params).map(function(key) {
        return encodeURIComponent(key) + '=' + encodeURIComponent(self._params[key]);
    }).join('&');
};
URLSearchParams.prototype.get = function(key) { return this._params.hasOwnProperty(key) ? this._params[key] : null; };
URLSearchParams.prototype.set = function(key, value) { this._params[key] = String(value); };
URLSearchParams.prototype.append = function(key, value) { this._params[key] = String(value); };
URLSearchParams.prototype.has = function(key) { return this._params.hasOwnProperty(key); };
URLSearchParams.prototype.delete = function(key) { delete this._params[key]; };
URLSearchParams.prototype.keys = function() { return Object.keys(this._params); };
URLSearchParams.prototype.values = function() {
    var self = this;
    return Object.keys(this._params).map(function(k) { return self._params[k]; });
};
URLSearchParams.prototype.entries = function() {
    var self = this;
    return Object.keys(this._params).map(function(k) { return [k, self._params[k]]; });
};
URLSearchParams.prototype.forEach = function(callback) {
    var self = this;
    Object.keys(this._params).forEach(function(key) { callback(self._params[key], key, self); });
};
URLSearchParams.prototype.getAll = function(key) {
    return this._params.hasOwnProperty(key) ? [this._params[key]] : [];
};
URLSearchParams.prototype.sort = function() {
    var sorted = {};
    var self = this;
    Object.keys(this._params).sort().forEach(function(k) { sorted[k] = self._params[k]; });
    this._params = sorted;
};

if (typeof TextEncoder === 'undefined') {
    globalThis.TextEncoder = function() {};
    TextEncoder.prototype.encode = function(str) {
        var hex = __crypto_utf8_to_hex(str);
        var bytes = new Uint8Array(hex.length / 2);
        for (var i = 0; i < hex.length; i += 2) {
            bytes[i / 2] = parseInt(hex.substring(i, i + 2), 16);
        }
        return bytes;
    };
}
if (typeof TextDecoder === 'undefined') {
    globalThis.TextDecoder = function() {};
    TextDecoder.prototype.decode = function(data) {
        var bytes = data;
        if (data instanceof ArrayBuffer) bytes = new Uint8Array(data);
        var hex = '';
        for (var i = 0; i < bytes.length; i++) {
            hex += bytes[i].toString(16).padStart(2, '0');
        }
        return __crypto_hex_to_utf8(hex);
    };
}

var cheerio = {
    load: function(html) {
        var docId = __cheerio_load(html);
        var $ = function(selector, context) {
            if (selector && selector._elementIds) return selector;
            if (context && context._elementIds && context._elementIds.length > 0) {
                var allIds = [];
                for (var i = 0; i < context._elementIds.length; i++) {
                    var childIdsJson = __cheerio_find(docId, context._elementIds[i], selector);
                    var childIds = JSON.parse(childIdsJson);
                    allIds = allIds.concat(childIds);
                }
                return createCheerioWrapperFromIds(docId, allIds);
            }
            return createCheerioWrapper(docId, selector);
        };
        $.html = function(el) {
            if (el && el._elementIds && el._elementIds.length > 0) {
                return __cheerio_html(docId, el._elementIds[0]);
            }
            return __cheerio_html(docId, '');
        };
        return $;
    }
};

function createCheerioWrapper(docId, selector) {
    var elementIds;
    if (typeof selector === 'string') {
        var idsJson = __cheerio_select(docId, selector);
        elementIds = JSON.parse(idsJson);
    } else {
        elementIds = [];
    }
    return createCheerioWrapperFromIds(docId, elementIds);
}

function createCheerioWrapperFromIds(docId, ids) {
    var wrapper = {
        _docId: docId,
        _elementIds: ids,
        length: ids.length,
        each: function(callback) {
            for (var i = 0; i < ids.length; i++) {
                var elWrapper = createCheerioWrapperFromIds(docId, [ids[i]]);
                callback.call(elWrapper, i, elWrapper);
            }
            return wrapper;
        },
        find: function(sel) {
            var allIds = [];
            for (var i = 0; i < ids.length; i++) {
                var childIdsJson = __cheerio_find(docId, ids[i], sel);
                var childIds = JSON.parse(childIdsJson);
                allIds = allIds.concat(childIds);
            }
            return createCheerioWrapperFromIds(docId, allIds);
        },
        text: function() {
            if (ids.length === 0) return '';
            return __cheerio_text(docId, ids.join(','));
        },
        html: function() {
            if (ids.length === 0) return '';
            return __cheerio_inner_html(docId, ids[0]);
        },
        attr: function(name) {
            if (ids.length === 0) return undefined;
            var val = __cheerio_attr(docId, ids[0], name);
            return val === '__UNDEFINED__' ? undefined : val;
        },
        first: function() { return createCheerioWrapperFromIds(docId, ids.length > 0 ? [ids[0]] : []); },
        last: function() { return createCheerioWrapperFromIds(docId, ids.length > 0 ? [ids[ids.length - 1]] : []); },
        next: function() {
            var nextIds = [];
            for (var i = 0; i < ids.length; i++) {
                var nextId = __cheerio_next(docId, ids[i]);
                if (nextId && nextId !== '__NONE__') nextIds.push(nextId);
            }
            return createCheerioWrapperFromIds(docId, nextIds);
        },
        prev: function() {
            var prevIds = [];
            for (var i = 0; i < ids.length; i++) {
                var prevId = __cheerio_prev(docId, ids[i]);
                if (prevId && prevId !== '__NONE__') prevIds.push(prevId);
            }
            return createCheerioWrapperFromIds(docId, prevIds);
        },
        eq: function(index) {
            if (index >= 0 && index < ids.length) return createCheerioWrapperFromIds(docId, [ids[index]]);
            return createCheerioWrapperFromIds(docId, []);
        },
        get: function(index) {
            if (typeof index === 'number') {
                if (index >= 0 && index < ids.length) return createCheerioWrapperFromIds(docId, [ids[index]]);
                return undefined;
            }
            return ids.map(function(id) { return createCheerioWrapperFromIds(docId, [id]); });
        },
        map: function(callback) {
            var results = [];
            for (var i = 0; i < ids.length; i++) {
                var elWrapper = createCheerioWrapperFromIds(docId, [ids[i]]);
                var result = callback.call(elWrapper, i, elWrapper);
                if (result !== undefined && result !== null) results.push(result);
            }
            return {
                length: results.length,
                get: function(index) { return typeof index === 'number' ? results[index] : results; },
                toArray: function() { return results; }
            };
        },
        filter: function(selectorOrCallback) {
            if (typeof selectorOrCallback === 'function') {
                var filteredIds = [];
                for (var i = 0; i < ids.length; i++) {
                    var elWrapper = createCheerioWrapperFromIds(docId, [ids[i]]);
                    var result = selectorOrCallback.call(elWrapper, i, elWrapper);
                    if (result) filteredIds.push(ids[i]);
                }
                return createCheerioWrapperFromIds(docId, filteredIds);
            }
            return wrapper;
        },
        children: function(sel) { return this.find(sel || '*'); },
        parent: function() { return createCheerioWrapperFromIds(docId, []); },
        toArray: function() { return ids.map(function(id) { return createCheerioWrapperFromIds(docId, [id]); }); }
    };
    return wrapper;
}

var require = function(moduleName) {
    if (moduleName === 'cheerio' || moduleName === 'cheerio-without-node-native' || moduleName === 'react-native-cheerio') {
        return cheerio;
    }
    if (moduleName === 'crypto-js') {
        return CryptoJS;
    }
    throw new Error("Module '" + moduleName + "' is not available");
};

