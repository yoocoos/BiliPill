"""Zero-dependency Python client & Function Calling dispatcher for BiliPill."""

from __future__ import annotations

import json
import os
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any


class BiliPillClient:
    def __init__(
        self,
        base_url: str = "http://127.0.0.1:22333",
        timeout: float = 15.0,
        exe_path: str | None = None,
        auto_launch: bool = True,
    ) -> None:
        self.base_url = base_url.rstrip("/")
        self.timeout = timeout
        self.exe_path = exe_path or os.environ.get("BILIPILL_EXE")
        self.auto_launch = auto_launch

    def _resolve_exe_path(self) -> Path | None:
        if self.exe_path:
            p = Path(self.exe_path)
            if p.is_file():
                return p
        # Auto-discover BiliPill.exe next to this script or in current working directory
        for candidate in (
            Path(__file__).resolve().parent / "BiliPill.exe",
            Path.cwd() / "BiliPill.exe",
        ):
            if candidate.is_file():
                return candidate
        return None

    def ensure_running(self, wait_seconds: float = 6.0) -> bool:
        """Check if BiliPill is listening; if not and exe is available, launch it and wait until ready."""
        if self.is_alive():
            return True

        exe = self._resolve_exe_path()
        if not exe:
            return False

        try:
            creationflags = (
                getattr(subprocess, "DETACHED_PROCESS", 0)
                | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
                | getattr(subprocess, "CREATE_NO_WINDOW", 0)
            )
            subprocess.Popen(
                [str(exe)],
                cwd=str(exe.parent),
                creationflags=creationflags,
                close_fds=True,
            )
        except Exception:
            return False

        deadline = time.monotonic() + wait_seconds
        while time.monotonic() < deadline:
            time.sleep(0.3)
            if self.is_alive():
                return True
        return False

    def is_alive(self) -> bool:
        try:
            req = urllib.request.Request(f"{self.base_url}/api/health", method="GET")
            with urllib.request.urlopen(req, timeout=0.6) as resp:
                return resp.status == 200
        except Exception:
            return False

    def _send(self, method: str, path: str, body: dict[str, Any] | None = None) -> dict[str, Any]:
        url = f"{self.base_url}{path}"
        data = json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None
        headers = {"Content-Type": "application/json; charset=utf-8"} if data is not None else {}
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        with urllib.request.urlopen(req, timeout=self.timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))

    def _request(
        self,
        method: str,
        path: str,
        body: dict[str, Any] | None = None,
        allow_auto_launch: bool = True,
    ) -> dict[str, Any]:
        try:
            return self._send(method, path, body)
        except urllib.error.HTTPError as e:
            raw = e.read().decode("utf-8", errors="replace")
            try:
                return json.loads(raw)
            except Exception:
                return {"ok": False, "message": f"HTTP {e.code}: {raw}"}
        except Exception as e:
            if allow_auto_launch and self.auto_launch and self.ensure_running():
                try:
                    return self._send(method, path, body)
                except urllib.error.HTTPError as retry_http:
                    raw = retry_http.read().decode("utf-8", errors="replace")
                    try:
                        return json.loads(raw)
                    except Exception:
                        return {"ok": False, "message": f"HTTP {retry_http.code}: {raw}"}
                except Exception as retry_err:
                    return {"ok": False, "message": f"BiliPill 已启动但请求失败: {retry_err}"}
            return {"ok": False, "message": f"无法连接到 BiliPill ({self.base_url})，请确认 BiliPill 正在运行: {e}"}

    def status(self) -> dict[str, Any]:
        return self._request("GET", "/api/status")

    def folders(self) -> dict[str, Any]:
        return self._request("GET", "/api/folders")

    def tracks(self, limit: int = 50) -> dict[str, Any]:
        return self._request("GET", f"/api/tracks?limit={limit}")

    def search(self, query: str, limit: int = 5, music_only: bool = False) -> dict[str, Any]:
        q = urllib.parse.urlencode({"query": query, "limit": limit, "musicOnly": str(music_only).lower()})
        return self._request("GET", f"/api/search?{q}")

    def search_and_play(self, query: str, pick_index: int = 0, limit: int = 10, music_only: bool = False) -> dict[str, Any]:
        return self._request("POST", "/api/search-play", {
            "query": query,
            "pickIndex": pick_index,
            "limit": limit,
            "musicOnly": music_only,
        })

    def play(self, *, url: str | None = None, bvid: str | None = None, index: int | None = None, keyword: str | None = None) -> dict[str, Any]:
        payload: dict[str, Any] = {}
        if url:
            payload["url"] = url
        if bvid:
            payload["bvid"] = bvid
        if index is not None:
            payload["index"] = index
        if keyword:
            payload["keyword"] = keyword
        return self._request("POST", "/api/play", payload)

    def switch_folder(self, *, name: str | None = None, folder_id: int | None = None, auto_play: bool = True) -> dict[str, Any]:
        payload: dict[str, Any] = {"autoPlay": auto_play}
        if folder_id is not None:
            payload["id"] = folder_id
        if name:
            payload["name"] = name
        return self._request("POST", "/api/folder", payload)

    def pause(self) -> dict[str, Any]:
        return self._request("POST", "/api/pause", {})

    def resume(self) -> dict[str, Any]:
        return self._request("POST", "/api/resume", {})

    def toggle(self) -> dict[str, Any]:
        return self._request("POST", "/api/toggle", {})

    def next_track(self) -> dict[str, Any]:
        return self._request("POST", "/api/next", {})

    def prev_track(self) -> dict[str, Any]:
        return self._request("POST", "/api/prev", {})

    def set_volume(self, *, percent: int | None = None, delta: int | None = None) -> dict[str, Any]:
        payload: dict[str, Any] = {}
        if percent is not None:
            payload["percent"] = percent
        if delta is not None:
            payload["delta"] = delta
        return self._request("POST", "/api/volume", payload)

    def set_mode(self, mode: str) -> dict[str, Any]:
        return self._request("POST", "/api/mode", {"mode": mode})

    def show_pill(self) -> dict[str, Any]:
        return self._request("POST", "/api/show", {})

    def hide_pill(self) -> dict[str, Any]:
        if not self.is_alive():
            return {"ok": True, "message": "BiliPill 未运行"}
        return self._request("POST", "/api/hide", {}, allow_auto_launch=False)

    def quit_app(self) -> dict[str, Any]:
        if not self.is_alive():
            return {"ok": True, "message": "BiliPill 未运行，无需关闭"}
        return self._request("POST", "/api/quit", {}, allow_auto_launch=False)

    def queue_add(
        self,
        items: list[str | dict[str, Any]] | str,
        *,
        position: str = "end",
        replace: bool = False,
        play_now: bool | None = None,
        playlist_title: str | None = None,
        music_only: bool = False,
    ) -> dict[str, Any]:
        item_list = [items] if isinstance(items, str) else list(items)
        payload: dict[str, Any] = {
            "items": item_list,
            "position": position,
            "replace": replace,
            "musicOnly": music_only,
        }
        if play_now is not None:
            payload["playNow"] = play_now
        if playlist_title:
            payload["playlistTitle"] = playlist_title
        return self._request("POST", "/api/queue/add", payload)

    def queue_remove(self, *, index: int | None = None, bvid: str | None = None, keyword: str | None = None) -> dict[str, Any]:
        payload: dict[str, Any] = {}
        if index is not None:
            payload["index"] = index
        if bvid:
            payload["bvid"] = bvid
        if keyword:
            payload["keyword"] = keyword
        return self._request("POST", "/api/queue/remove", payload)

    def queue_clear(self) -> dict[str, Any]:
        return self._request("POST", "/api/queue/clear", {})


def dispatch_tool_call(
    tool_name: str,
    arguments: dict[str, Any] | str,
    base_url: str = "http://127.0.0.1:22333",
    exe_path: str | None = None,
) -> dict[str, Any]:
    """Directly execute an OpenAI / Gemini / DeepSeek function call against BiliPill."""
    args = json.loads(arguments) if isinstance(arguments, str) else (arguments or {})
    client = BiliPillClient(base_url=base_url, exe_path=exe_path)

    if tool_name == "bilipill_search":
        return client.search(
            query=args.get("query", ""),
            limit=int(args.get("limit", 6)),
            music_only=bool(args.get("musicOnly", False)),
        )

    if tool_name == "bilipill_search_and_play":
        return client.search_and_play(
            query=args.get("query", ""),
            music_only=bool(args.get("musicOnly", False)),
        )

    if tool_name == "bilipill_control":
        action = str(args.get("action", "status")).lower()
        if action == "status":
            return client.status()
        if action == "pause":
            return client.pause()
        if action == "resume":
            return client.resume()
        if action == "toggle":
            return client.toggle()
        if action == "next":
            return client.next_track()
        if action == "prev":
            return client.prev_track()
        if action == "volume":
            return client.set_volume(percent=args.get("percent"), delta=args.get("delta"))
        if action == "mode":
            return client.set_mode(args.get("mode", "sequential"))
        if action in ("hide", "minimize"):
            return client.hide_pill()
        if action == "show":
            return client.show_pill()
        if action in ("quit", "exit", "close"):
            return client.quit_app()
        return {"ok": False, "message": f"未知 action: {action}"}

    if tool_name == "bilipill_switch_folder":
        name = args.get("name")
        if not name:
            return client.folders()
        return client.switch_folder(name=name)

    if tool_name == "bilipill_manage_playlist":
        action = str(args.get("action", "list")).lower()
        if action == "list":
            return client.tracks()
        if action == "clear":
            return client.queue_clear()
        if action == "remove":
            return client.queue_remove(
                index=args.get("index"),
                bvid=args.get("bvid"),
                keyword=args.get("keyword"),
            )
        items = args.get("items") or []
        if isinstance(items, str):
            items = [items]
        if action == "add":
            return client.queue_add(
                items,
                position="end",
                replace=False,
                play_now=args.get("playNow"),
                playlist_title=args.get("playlistTitle"),
                music_only=bool(args.get("musicOnly", False)),
            )
        if action == "add_next":
            return client.queue_add(
                items,
                position="next",
                replace=False,
                play_now=args.get("playNow"),
                playlist_title=args.get("playlistTitle"),
                music_only=bool(args.get("musicOnly", False)),
            )
        if action == "create_playlist":
            return client.queue_add(
                items,
                position="end",
                replace=True,
                play_now=args.get("playNow", True),
                playlist_title=args.get("playlistTitle") or "AI 推荐歌单",
                music_only=bool(args.get("musicOnly", False)),
            )
        return {"ok": False, "message": f"未知 action: {action}"}

    if tool_name == "bilipill_play_url":
        return client.play(url=args.get("url"), keyword=args.get("keyword"))

    return {"ok": False, "message": f"未知工具: {tool_name}"}


if __name__ == "__main__":
    bp = BiliPillClient()
    print(json.dumps(bp.status(), ensure_ascii=False, indent=2))
