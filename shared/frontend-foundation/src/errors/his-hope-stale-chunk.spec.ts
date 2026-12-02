import {
  HIS_HOPE_STALE_CHUNK_RELOAD_KEY,
  isHisHopeStaleChunkError,
  reloadOnceForStaleChunk,
} from "./his-hope-stale-chunk";

describe("stale chunk after a deploy", () => {
  function fakeWindow(stored?: string) {
    const storage = new Map<string, string>(stored ? [[HIS_HOPE_STALE_CHUNK_RELOAD_KEY, stored]] : []);
    const reload = jasmine.createSpy("reload");
    return {
      reload,
      storage,
      win: {
        location: { reload } as unknown as Location,
        sessionStorage: {
          getItem: (key: string) => storage.get(key) ?? null,
          setItem: (key: string, value: string) => void storage.set(key, value),
        } as unknown as Storage,
      },
    };
  }

  const chromium = new TypeError(
    "Failed to fetch dynamically imported module: https://operator.nacoms.com.vn/chunk-ZCC7ND7G.js",
  );

  it("recognises browser messages, wrapped rejections and ChunkLoadError", () => {
    expect(isHisHopeStaleChunkError(chromium)).toBeTrue();
    expect(isHisHopeStaleChunkError(new TypeError("Importing a module script failed."))).toBeTrue();
    expect(isHisHopeStaleChunkError({ rejection: chromium })).toBeTrue();
    expect(isHisHopeStaleChunkError({ name: "ChunkLoadError", message: "x" })).toBeTrue();
    expect(isHisHopeStaleChunkError(new Error("boom"))).toBeFalse();
    expect(isHisHopeStaleChunkError(null)).toBeFalse();
  });

  it("reloads once and records the time", () => {
    const { win, reload, storage } = fakeWindow();
    expect(reloadOnceForStaleChunk(chromium, win, 1_000_000)).toBeTrue();
    expect(reload).toHaveBeenCalledTimes(1);
    expect(storage.get(HIS_HOPE_STALE_CHUNK_RELOAD_KEY)).toBe("1000000");
  });

  it("does not loop when the chunk still fails right after the reload", () => {
    const { win, reload } = fakeWindow("1000000");
    expect(reloadOnceForStaleChunk(chromium, win, 1_030_000)).toBeFalse();
    expect(reload).not.toHaveBeenCalled();
  });

  it("reloads again for a later deploy", () => {
    const { win, reload } = fakeWindow("1000000");
    expect(reloadOnceForStaleChunk(chromium, win, 1_000_000 + 10 * 60_000)).toBeTrue();
    expect(reload).toHaveBeenCalled();
  });

  it("ignores other errors", () => {
    const { win, reload } = fakeWindow();
    expect(reloadOnceForStaleChunk(new Error("boom"), win)).toBeFalse();
    expect(reload).not.toHaveBeenCalled();
  });
});
