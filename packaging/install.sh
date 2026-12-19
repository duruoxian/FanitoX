#!/usr/bin/env bash
# Fanito Linux 安装脚本（Version 0.2.0）
#
# 做的事：
#   1. 把发布目录整体复制到 ~/.local/opt/fanito
#   2. 建 ~/.local/bin/fanito 软链
#   3. 装 fanito.desktop 到 ~/.local/share/applications
#   4. 装图标到 ~/.local/share/icons/hicolor/512x512/apps/fanito.png
#   5. 可选（--with-udev）：用 sudo 装 /etc/udev/rules.d/99-fanito.rules，建 fanito 组并把当前用户加进去
#
# 用法：
#   ./install.sh                          # 在解包目录里跑：默认用脚本同级目录当发布源
#   ./install.sh --src ~/下载/Fanito-0.2.0-linux-x64
#   ./install.sh Fanito-0.2.0-linux-x64.tar.gz
#   ./install.sh --with-udev              # 额外装 udev 规则（要 sudo）
#   ./install.sh --uninstall              # 全清（程序、软链、桌面项、图标、udev 规则）
#
# 可重复执行：每次都是「删旧目录再复制」，软链和桌面项直接覆盖。
# 前缀可用环境变量覆盖：FANITO_PREFIX=/usr/local ./install.sh（默认 $HOME/.local）

set -eu

APP_NAME="fanito"
APP_TITLE="Fanito"
VERSION="0.2.0"
PREFIX="${FANITO_PREFIX:-$HOME/.local}"

OPT_DIR="$PREFIX/opt/fanito"
BIN_DIR="$PREFIX/bin"
BIN_LINK="$BIN_DIR/fanito"
APPLICATIONS_DIR="$PREFIX/share/applications"
DESKTOP_FILE="$APPLICATIONS_DIR/fanito.desktop"
ICON_DIR="$PREFIX/share/icons/hicolor/512x512/apps"
ICON_FILE="$ICON_DIR/fanito.png"
ICON_NAME="fanito"

UDEV_RULES_PATH="/etc/udev/rules.d/99-fanito.rules"
UDEV_GROUP="fanito"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PAYLOAD=""
EXTRACT_DIR=""
SRC_ARG=""
WITH_UDEV=0
DO_UNINSTALL=0
TARGET_USER="$(id -un 2>/dev/null || echo "$USER")"

say()  { printf '[fanito] %s\n' "$*"; }
die()  { printf '[fanito] 错误：%s\n' "$*" >&2; exit 1; }

usage() {
    cat <<'EOF'
Fanito Linux 安装脚本

用法：
  ./install.sh                         在解包目录里跑（默认用脚本同级目录当发布源）
  ./install.sh --src <目录>            指定发布目录
  ./install.sh <包.tar.gz>             直接从 tar.gz 解包安装
  ./install.sh --with-udev             额外装 udev 规则（要 sudo，建 fanito 组）
  ./install.sh --uninstall             全清：程序、软链、桌面项、图标、udev 规则
  ./install.sh --help                  看这段

安装位置（FANITO_PREFIX 可改，默认 ~/.local）：
  程序    ~/.local/opt/fanito
  启动器  ~/.local/bin/fanito -> ~/.local/opt/fanito/fanito
  菜单项  ~/.local/share/applications/fanito.desktop
  图标    ~/.local/share/icons/hicolor/512x512/apps/fanito.png
  可选    /etc/udev/rules.d/99-fanito.rules（--with-udev）
EOF
}

# 退出时清掉临时解包目录
cleanup() {
    if [ -n "$EXTRACT_DIR" ] && [ -d "$EXTRACT_DIR" ]; then
        rm -rf "$EXTRACT_DIR"
    fi
    return 0
}
trap cleanup EXIT

# 以 root 执行（已是 root 就直接跑，否则走 sudo；两者都没有返回 1）
run_root() {
    if [ "$(id -u)" -eq 0 ]; then
        "$@"
    elif command -v sudo >/dev/null 2>&1; then
        sudo "$@"
    else
        return 1
    fi
}

# 在若干候选目录里找发布资源（兼容仓库布局 packaging/xxx 与发布包布局 ./packaging/xxx）
find_asset() {
    local rel="$1" d
    for d in "$PAYLOAD" "$PAYLOAD/packaging" "$PAYLOAD/packaging/udev" \
             "$SCRIPT_DIR" "$SCRIPT_DIR/packaging" "$SCRIPT_DIR/udev" \
             "$SCRIPT_DIR/packaging/udev"; do
        [ -n "$d" ] || continue
        if [ -f "$d/$rel" ]; then
            printf '%s\n' "$d/$rel"
            return 0
        fi
    done
    return 1
}

# 定位发布目录：--src 显式给，否则脚本同级 / 同级 dist/linux / ../dist/linux 里找 fanito 可执行文件
resolve_payload() {
    if [ -n "$SRC_ARG" ]; then
        if [ -d "$SRC_ARG" ]; then
            PAYLOAD="$(cd "$SRC_ARG" && pwd)"
            say "发布源：$PAYLOAD"
            return 0
        fi
        case "$SRC_ARG" in
            *.tar.gz|*.tgz)
                EXTRACT_DIR="$(mktemp -d)"
                say "解包 $SRC_ARG -> $EXTRACT_DIR"
                tar -xzf "$SRC_ARG" -C "$EXTRACT_DIR"
                PAYLOAD="$EXTRACT_DIR"
                ;;
            *)
                die "只接受目录或 .tar.gz/.tgz：$SRC_ARG"
                ;;
        esac
        return 0
    fi

    local c
    for c in "$SCRIPT_DIR" "$SCRIPT_DIR/dist/linux" "$SCRIPT_DIR/../dist/linux"; do
        if [ -f "$c/$APP_NAME" ]; then
            PAYLOAD="$(cd "$c" && pwd)"
            say "发布源：$PAYLOAD"
            return 0
        fi
    done
    die "没找到 $APP_NAME 可执行文件，用 --src <解包目录> 指定发布目录"
}

install_app() {
    resolve_payload
    [ -f "$PAYLOAD/$APP_NAME" ] || die "$PAYLOAD 里没有 $APP_NAME，不像 Fanito 的发布目录"

    say "安装 $APP_TITLE $VERSION 到 $OPT_DIR"
    # 从已安装目录自己重装时不要把自己的源删掉
    if [ "$PAYLOAD" != "$OPT_DIR" ]; then
        rm -rf "$OPT_DIR"
        mkdir -p "$OPT_DIR"
        # 整个发布目录搬过去：程序、依赖、install.sh、packaging/ 一起留下，方便重装
        cp -a "$PAYLOAD"/. "$OPT_DIR"/
    else
        mkdir -p "$OPT_DIR"
        say "源就是安装目录，跳过复制，只修补入口"
    fi
    chmod +x "$OPT_DIR/$APP_NAME"

    say "创建启动软链 $BIN_LINK"
    mkdir -p "$BIN_DIR"
    rm -f "$BIN_LINK"
    ln -s "$OPT_DIR/$APP_NAME" "$BIN_LINK"

    install_desktop
    install_icon

    if [ "$WITH_UDEV" -eq 1 ]; then
        install_udev
    else
        say "跳过 udev（需要风扇手动控制时加 --with-udev 重跑）"
    fi

    say "完成。命令行启动：$BIN_LINK"
    say "桌面菜单里搜 \"$APP_TITLE\" 也能启动（该目录不在 PATH 时可加进 ~/.bashrc）"
}

install_desktop() {
    say "安装桌面入口 $DESKTOP_FILE"
    mkdir -p "$APPLICATIONS_DIR"

    local template tmp
    template="$(find_asset fanito.desktop || true)"
    tmp="$(mktemp)"

    if [ -n "$template" ]; then
        # .desktop 规范不做 ~ 展开，装的时候把模板里的 ~/.local 换成真实前缀
        sed -e "s|Exec=~/.local/bin/fanito|Exec=$BIN_LINK|" \
            -e "s|~/.local|$PREFIX|g" \
            "$template" > "$tmp"
    else
        say "发布包里没有 fanito.desktop，用内置模板生成"
        cat > "$tmp" <<EOF
[Desktop Entry]
Type=Application
Name=$APP_TITLE
Comment=Fanito 风扇与温度监控面板
Exec=$BIN_LINK
Icon=$ICON_NAME
Terminal=false
Categories=Utility;System;
StartupNotify=false
EOF
    fi

    cp "$tmp" "$DESKTOP_FILE"
    chmod 644 "$DESKTOP_FILE"
    rm -f "$tmp"

    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database "$APPLICATIONS_DIR" >/dev/null 2>&1 || true
    fi
}

install_icon() {
    local icon
    icon="$(find_asset fanito-512.png || true)"
    if [ -z "$icon" ]; then
        say "没找到 fanito-512.png，跳过图标（桌面项会没有图标）"
        return 0
    fi
    say "安装图标 $ICON_FILE"
    mkdir -p "$ICON_DIR"
    cp "$icon" "$ICON_FILE"
    chmod 644 "$ICON_FILE"

    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f "$PREFIX/share/icons/hicolor" >/dev/null 2>&1 || true
    fi
}

install_udev() {
    local rules
    rules="$(find_asset 99-fanito.rules || true)"
    if [ -z "$rules" ]; then
        say "没找到 99-fanito.rules，跳过 udev（仓库里应有 packaging/udev/99-fanito.rules）"
        return 0
    fi

    if [ "$(id -u)" -ne 0 ] && ! command -v sudo >/dev/null 2>&1; then
        say "没有 sudo，跳过 udev。需要时手动执行："
        say "  sudo install -D -m 644 $rules $UDEV_RULES_PATH"
        say "  sudo udevadm control --reload-rules && sudo udevadm trigger --subsystem-match=hwmon"
        return 0
    fi

    say "建系统组 $UDEV_GROUP（已存在则沿用）"
    run_root groupadd -f "$UDEV_GROUP" || say "建组失败，继续（规则里的 GROUP 需已存在）"

    say "把 $TARGET_USER 加进 $UDEV_GROUP 组（重新登录后生效）"
    if [ "$TARGET_USER" != "root" ]; then
        run_root usermod -aG "$UDEV_GROUP" "$TARGET_USER" || say "加组失败，继续"
    fi

    say "安装 udev 规则 $UDEV_RULES_PATH"
    run_root install -D -m 644 "$rules" "$UDEV_RULES_PATH" \
        || run_root cp "$rules" "$UDEV_RULES_PATH" \
        || { say "写不进 $UDEV_RULES_PATH，跳过"; return 0; }

    say "重载 udev 规则"
    run_root udevadm control --reload-rules || true
    run_root udevadm trigger --subsystem-match=hwmon || true
    say "udev 装好了：pwm1 / pwm1_enable 现在对 $UDEV_GROUP 组可写"
}

uninstall_all() {
    say "卸载 $APP_TITLE（前缀 $PREFIX）"

    if [ -d "$OPT_DIR" ]; then
        say "删程序目录 $OPT_DIR"
        rm -rf "$OPT_DIR"
    else
        say "$OPT_DIR 不存在，跳过"
    fi

    say "删软链 $BIN_LINK"
    rm -f "$BIN_LINK"

    say "删桌面入口 $DESKTOP_FILE"
    rm -f "$DESKTOP_FILE"

    say "删图标 $ICON_FILE"
    rm -f "$ICON_FILE"

    if command -v update-desktop-database >/dev/null 2>&1; then
        update-desktop-database "$APPLICATIONS_DIR" >/dev/null 2>&1 || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f "$PREFIX/share/icons/hicolor" >/dev/null 2>&1 || true
    fi

    if [ -e "$UDEV_RULES_PATH" ]; then
        if run_root rm -f "$UDEV_RULES_PATH"; then
            say "删 udev 规则 $UDEV_RULES_PATH"
            run_root udevadm control --reload-rules || true
            run_root udevadm trigger --subsystem-match=hwmon || true
        else
            say "删不了 $UDEV_RULES_PATH，手动执行：sudo rm -f $UDEV_RULES_PATH && sudo udevadm control --reload-rules"
        fi
    else
        say "没有系统级 udev 规则要删"
    fi

    # 组也回收：先把当前用户摘出去，组空了再删；失败就留着（不影响使用）
    if command -v getent >/dev/null 2>&1 && getent group "$UDEV_GROUP" >/dev/null 2>&1; then
        if [ "$TARGET_USER" != "root" ]; then
            run_root gpasswd -d "$TARGET_USER" "$UDEV_GROUP" >/dev/null 2>&1 || true
        fi
        if run_root groupdel "$UDEV_GROUP" >/dev/null 2>&1; then
            say "删系统组 $UDEV_GROUP"
        else
            say "组 $UDEV_GROUP 没删（可能有其他成员），需要时手动：sudo groupdel $UDEV_GROUP"
        fi
    fi

    say "卸载完成。用户配置（~/.config/fanito）原样保留，需要清可手动删"
}

# ------------------------------------------------------------------ 参数
while [ $# -gt 0 ]; do
    case "$1" in
        --src)
            [ $# -ge 2 ] || die "--src 后面要跟目录或 tar.gz"
            SRC_ARG="$2"
            shift 2
            ;;
        --src=*)
            SRC_ARG="${1#*=}"
            shift
            ;;
        --with-udev)
            WITH_UDEV=1
            shift
            ;;
        --uninstall)
            DO_UNINSTALL=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        -*)
            die "不认识的参数：$1（用 --help 看用法）"
            ;;
        *)
            [ -z "$SRC_ARG" ] || die "只能给一个发布源路径"
            SRC_ARG="$1"
            shift
            ;;
    esac
done

if [ "$DO_UNINSTALL" -eq 1 ]; then
    uninstall_all
else
    install_app
fi