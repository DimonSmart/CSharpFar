"""Read-only, explicitly installed Kitty no-UI kitten for CSharpFar.

Only the matched window is queried. No selection, environment, process data,
history, scrolling, terminal writes, or configuration changes.
"""
import json
from kitty.fast_data_types import get_options
from kittens.tui.handler import result_handler


def main(args):
    raise RuntimeError("Run as a Kitty no-UI kitten")


@result_handler(no_ui=True)
def handle_result(args, data, target_window_id, boss):
    if args[1:] not in (["state"], ["capture"]):
        raise ValueError("Unsupported CSharpFar viewport operation")
    window = boss.window_id_map.get(target_window_id)
    if window is None:
        raise ValueError("Matched window not found")
    screen = window.screen
    # Kitty 0.49.2 exposes whole-row scroll offset but not the fractional
    # pixel offset. Fail closed if pixel scrolling is configured.
    pixel_scroll = bool(get_options().pixel_scroll)
    animation = bool(window.scroll_animation.timer)
    alternate = screen.is_using_alternate_linebuf()
    at_bottom = screen.scrolled_by == 0 and not pixel_scroll and not animation and not alternate
    response = {
        "protocol": 1,
        "id": window.id,
        "created_at": window.created_at,
        "columns": screen.columns,
        "lines": screen.lines,
        "in_alternate_screen": alternate,
        "scrolled_by": screen.scrolled_by,
        "pixel_scroll": pixel_scroll,
        "scroll_animation": animation,
        "screen": window.as_text(as_ansi=True, add_history=False, add_wrap_markers=True, add_cursor=True)
                  if args[1] == "capture" and at_bottom else None,
    }
    return json.dumps(response, ensure_ascii=True)
