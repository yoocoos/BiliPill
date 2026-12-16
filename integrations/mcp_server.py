"""Zero-dependency stdio MCP (Model Context Protocol) server bridging any MCP AI assistant to BiliPill.

Usage in MCP client config:
  {
    "mcpServers": {
      "bilipill": {
        "command": "python",
        "args": ["path/to/BiliPill/integrations/mcp_server.py"]
      }
    }
  }
"""

from __future__ import annotations

import json
import os
import sys
from pathlib import Path
from typing import Any

# Allow importing sibling bilipill_client.py regardless of working directory
sys.path.insert(0, str(Path(__file__).resolve().parent))
from bilipill_client import dispatch_tool_call  # noqa: E402

BASE_URL = os.environ.get("BILIPILL_URL", "http://127.0.0.1:22333")

MCP_TOOLS = [
    {
        "name": "bilipill_search",
        "description": "在 B 站搜索歌曲候选列表（已按音乐相关性智能重排，返回标题、UP主、分区、时长、播放量与 bvid）。点歌时优先调用本工具看候选，辨别过滤掉解说/拆解/教学/鬼畜后，再把最合适的 bvid 传给 bilipill_play_url 播放。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "歌名、歌手或风格关键词"},
                "limit": {"type": "integer", "description": "返回候选数量 (1-15)，默认 6"},
                "musicOnly": {"type": "boolean", "description": "是否仅限 B 站音乐区，默认 false"},
            },
            "required": ["query"],
        },
    },
    {
        "name": "bilipill_search_and_play",
        "description": "一键搜索并立即播放智能重排后的第 1 首结果（已内置音乐分区加权与解说/鬼畜降权）。追求精准选歌请优先用 bilipill_search + bilipill_play_url。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "歌名、歌手或风格关键词"},
                "musicOnly": {"type": "boolean", "description": "是否仅限 B 站音乐区，默认 false"},
            },
            "required": ["query"],
        },
    },
    {
        "name": "bilipill_control",
        "description": "控制 BiliPill 音乐播放与窗口状态：状态(status)、暂停(pause)、继续(resume)、切换(toggle)、下一首(next)、上一首(prev)、音量(volume)、模式(mode)、隐藏药丸到托盘(hide)、显示药丸(show)、关闭软件(quit)。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["status", "pause", "resume", "toggle", "next", "prev", "volume", "mode", "hide", "show", "quit"],
                },
                "percent": {"type": "integer", "description": "音量百分比 0-100（action=volume 时使用）"},
                "delta": {"type": "integer", "description": "音量相对增减如 10 或 -10（action=volume 时使用）"},
                "mode": {"type": "string", "enum": ["sequential", "shuffle", "repeat_one"]},
            },
            "required": ["action"],
        },
    },
    {
        "name": "bilipill_switch_folder",
        "description": "列出或切换播放用户 B 站账号下的收藏夹 / 订阅合集。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "name": {"type": "string", "description": "收藏夹名称关键词；留空则返回全部收藏夹列表"},
            },
        },
    },
    {
        "name": "bilipill_manage_playlist",
        "description": "向当前播放列表追加一首或多首不同的歌(add)、插播为下一首(add_next)、创建全新 AI 推荐歌单(create_playlist)、移除歌曲(remove)、清空(clear)或查看歌单(list)。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["add", "add_next", "create_playlist", "remove", "clear", "list"],
                },
                "items": {
                    "type": "array",
                    "items": {"type": "string"},
                    "description": "歌名关键词、BV 号或 B 站链接数组（可一次加多首不同的歌）",
                },
                "playlistTitle": {"type": "string", "description": "新歌单名称"},
                "playNow": {"type": "boolean", "description": "添加后是否立即播放第一首"},
                "musicOnly": {"type": "boolean", "description": "按关键词搜歌时是否仅限音乐区"},
                "keyword": {"type": "string", "description": "remove 时按歌名移除"},
                "index": {"type": "integer", "description": "remove 时按列表序号移除"},
            },
            "required": ["action"],
        },
    },
    {
        "name": "bilipill_play_url",
        "description": "播放任意 B 站链接（收藏夹/合集/系列/多P视频 BV 号/b23.tv），或在当前歌单按歌名切歌。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "url": {"type": "string", "description": "B 站链接或 BV 号"},
                "keyword": {"type": "string", "description": "当前歌单内的歌名关键词"},
            },
        },
    },
]


def send_message(msg: dict[str, Any]) -> None:
    sys.stdout.write(json.dumps(msg, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def handle_request(req: dict[str, Any]) -> None:
    method = req.get("method", "")
    req_id = req.get("id")
    params = req.get("params") or {}

    if method == "initialize":
        send_message({
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": "2024-11-05",
                "capabilities": {"tools": {}},
                "serverInfo": {"name": "bilipill-mcp", "version": "1.0.0"},
            },
        })
        return

    if method == "notifications/initialized":
        return

    if method == "ping":
        send_message({"jsonrpc": "2.0", "id": req_id, "result": {}})
        return

    if method == "tools/list":
        send_message({"jsonrpc": "2.0", "id": req_id, "result": {"tools": MCP_TOOLS}})
        return

    if method == "tools/call":
        name = params.get("name", "")
        arguments = params.get("arguments") or {}
        result = dispatch_tool_call(name, arguments, base_url=BASE_URL)
        send_message({
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "content": [{"type": "text", "text": json.dumps(result, ensure_ascii=False)}],
                "isError": not bool(result.get("ok", False)),
            },
        })
        return

    if req_id is not None:
        send_message({
            "jsonrpc": "2.0",
            "id": req_id,
            "error": {"code": -32601, "message": f"Method not found: {method}"},
        })


def main() -> None:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
            handle_request(req)
        except Exception as e:
            sys.stderr.write(f"[bilipill-mcp] error: {e}\n")
            sys.stderr.flush()


if __name__ == "__main__":
    main()
