#!/usr/bin/env bash
# Fanito Linux 安装脚本
#
# 做的事：
#   1. 把发布目录整体复制到 ~/.local/opt/fanito
#   2. 建 ~/.local/bin/fanito 软链
#   3. 装 fanito.desktop 到 ~/.local/share/applications
#   4. 装图标到 ~/.local/share/icons/hicolor/512x512/apps/fanito.png
#   5. 可选（--with-udev）：用 sudo 装 /etc/udev/rules.d/99-fanito.rules，建 fanito 组并把发起安装的用户加进去
#
# 用法：
#   ./install.sh                          # 在解包目录里跑：默认用脚本同级目录当发布源
#   ./install.sh --src ~/下载/Fanito-<版本>-linux-x64
#   ./install.sh Fanito-<版本>-linux-x64.tar.gz
#   ./install.sh --with-udev              # 额外装 udev 规则（要 sudo）
#   ./install.sh --uninstall              # 全清（程序、软链、桌面项、图标、udev 规则）
#
# 版本号不写死：安装时从发布目录的 fanito.deps.json 读，和构建产物同源。
# 可重复执行：每次都是「删旧目录再复制」，软链和桌面项直接覆盖。
# 前缀可用环境变量覆盖：FANITO_PREFIX=/usr/local ./install.sh（默认 $HOME/.local）

set -eu

APP_NAME="fanito"
APP_TITLE="Fanito"
VERSION=""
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
SRC_GIVEN=0
WITH_UDEV=0
DO_UNINSTALL=0
# 用 sudo 跑时 $USER 会变成 root，发起安装的用户在 SUDO_USER 里
TARGET_USER="${SUDO_USER:-$(id -un 2>/dev/null || printf '%s' "${USER:-}")}"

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

# 从发布目录的 deps.json 读版本（"fanito/<版本>": {...}），读不到返回 1，由调用方兜底
detect_version() {
    local dir="$1" deps="$1/$APP_NAME.deps.json" v
    [ -f "$deps" ] || return 1
    v="$(sed -n 's/.*"fanito\/\([0-9][0-9A-Za-z.+-]*\)".*/\1/p' "$deps" | head -n 1)"
    [ -n "$v" ] || return 1
    printf '%s\n' "$v"
}

# 可选校验：同名 .sha256 文件或 FANITO_TARBALL_SHA256 环境变量存在时核对，对不上直接失败
verify_checksum() {
    local tarball="$1" expected="" actual=""
    if [ -n "${FANITO_TARBALL_SHA256:-}" ]; then
        expected="${FANITO_TARBALL_SHA256%% *}"
    elif [ -f "$tarball.sha256" ]; then
        expected="$(cut -d' ' -f1 < "$tarball.sha256")"
    fi
    [ -n "$expected" ] || return 0
    command -v sha256sum >/dev/null 2>&1 || die "需要 sha256sum 校验 $tarball 的校验和"
    actual="$(sha256sum "$tarball" | cut -d' ' -f1)"
    [ "$expected" = "$actual" ] || die "校验和不匹配：期望 $expected，实际 $actual"
    say "校验和一致：$actual"
}

# 复制前检查符号链接：指向绝对路径、或解析后跑到发布目录外面的，一律拒绝安装。
# tar 解包分支与 --src <目录> 分支都走这里，目录树内部的相对链接照常保留。
reject_unsafe_links() {
    local dir="$1" root link target parent resolved
    root="$(cd "$dir" && pwd -P)"
    while IFS= read -r link; do
        [ -n "$link" ] || continue
        target="$(readlink "$link" 2>/dev/null || true)"
        [ -n "$target" ] || continue
        case "$target" in
            /*) die "发布包里的 $link 指向绝对路径 $target，拒绝安装" ;;
        esac
        parent="$(dirname "$link")"
        resolved="$(cd "$parent" 2>/dev/null && cd "$(dirname "$target")" 2>/dev/null \
            && printf '%s/%s' "$(pwd -P)" "$(basename "$target")")" || continue
        case "$resolved" in
            "$root"|"$root"/*) ;;
            *) die "发布包里的 $link 指向 $resolved，跑到发布目录外面，拒绝安装" ;;
        esac
    done <<EOF
$(find "$dir" -type l 2>/dev/null)
EOF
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

# --with-udev 只认脚本自己所在目录里的规则：发布包里规则和安装脚本同级，
# 从 tar 载荷里带进来的 99-fanito.rules 不装（规则里的 RUN+= 会以 root 执行）
find_trusted_rules() {
    local d
    for d in "$SCRIPT_DIR/packaging/udev" "$SCRIPT_DIR/udev" "$SCRIPT_DIR"; do
        if [ -f "$d/99-fanito.rules" ]; then
            printf '%s\n' "$d/99-fanito.rules"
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
                verify_checksum "$SRC_ARG"
                say "解包 $SRC_ARG -> $EXTRACT_DIR"
                tar -xzf "$SRC_ARG" -C "$EXTRACT_DIR" --no-same-owner
                reject_unsafe_links "$EXTRACT_DIR"
                PAYLOAD="$EXTRACT_DIR"
                # 包内带顶层目录时（Fanito-<版本>-linux-x64/）往下走一层
                if [ ! -f "$PAYLOAD/$APP_NAME" ]; then
                    local inner
                    inner="$(find "$EXTRACT_DIR" -mindepth 1 -maxdepth 1 -type d | head -n 1)"
                    if [ -n "$inner" ] && [ -f "$inner/$APP_NAME" ]; then
                        PAYLOAD="$inner"
                    fi
                fi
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
    # 复制前统一检查链接：--src <目录> 与 tar 解包两条路径都覆盖，防止 cp -a 把越界链接搬进安装目录
    reject_unsafe_links "$PAYLOAD"

    VERSION="$(detect_version "$PAYLOAD" || true)"
    [ -n "$VERSION" ] || VERSION="unknown"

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
    # 目标若是符号链接就跳过 chmod，免得改到链接指向的无关文件
    if [ -L "$OPT_DIR/$APP_NAME" ]; then
        say "注意：$OPT_DIR/$APP_NAME 是符号链接，跳过 chmod"
    else
        chmod +x "$OPT_DIR/$APP_NAME"
    fi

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

# 按 Desktop Entry 规范拼 Exec 字段：整体加双引号，内部 " ` $ \ 前加反斜杠，% 写成 %%
exec_field() {
    printf '%s' "$1" \
        | sed -e 's/[\\"`$]/\\&/g' -e 's/%/%%/g' -e 's/^/"/' -e 's/$/"/'
}

# 往目标路径写文件：先删（只删链接本身），再写，避免顺着已有符号链接写穿到别处
put_file() {
    local src="$1" dst="$2" mode="$3"
    rm -f "$dst"
    cp "$src" "$dst"
    if [ -L "$dst" ]; then
        say "注意：$dst 是符号链接，跳过 chmod"
    else
        chmod "$mode" "$dst"
    fi
}

install_desktop() {
    say "安装桌面入口 $DESKTOP_FILE"
    mkdir -p "$APPLICATIONS_DIR"

    local template tmp line prefix_src exec_value
    template="$(find_asset fanito.desktop || true)"
    tmp="$(mktemp)"
    exec_value="$(exec_field "$BIN_LINK")"
    prefix_src='~/.local'

    if [ -n "$template" ]; then
        # .desktop 规范不做 ~ 展开，装的时候把模板里的 ~/.local 换成真实前缀；
        # 顺便去掉 Windows 检出可能带来的行尾 \r。
        while IFS= read -r line || [ -n "$line" ]; do
            line="${line%$'\r'}"
            case "$line" in
                Exec=*) printf 'Exec=%s\n' "$exec_value" ;;
                *) printf '%s\n' "${line/"$prefix_src"/"$PREFIX"}" ;;
            esac
        done < "$template" > "$tmp"
    else
        say "发布包里没有 fanito.desktop，用内置模板生成"
        cat > "$tmp" <<EOF
[Desktop Entry]
Type=Application
Name=$APP_TITLE
Comment=Fanito 风扇与温度监控面板
Exec=$exec_value
Icon=$ICON_NAME
Terminal=false
Categories=Utility;System;
StartupNotify=false
EOF
    fi

    put_file "$tmp" "$DESKTOP_FILE" 644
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
    put_file "$icon" "$ICON_FILE" 644

    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t -f "$PREFIX/share/icons/hicolor" >/dev/null 2>&1 || true
    fi
}

install_udev() {
    local rules
    rules="$(find_trusted_rules || true)"
    if [ -z "$rules" ]; then
        say "没找到 99-fanito.rules（应在安装脚本旁的 packaging/udev/），跳过 udev"
        return 0
    fi

    if [ "$(id -u)" -ne 0 ] && ! command -v sudo >/dev/null 2>&1; then
        say "没有 sudo，跳过 udev。需要时手动执行（先建组、再把登录用户加进去，重新登录后生效）："
        say "  sudo groupadd -f $UDEV_GROUP"
        say "  sudo usermod -aG $UDEV_GROUP \$USER"
        say "  sudo install -D -m 644 $rules $UDEV_RULES_PATH"
        say "  sudo udevadm control --reload-rules && sudo udevadm trigger --subsystem-match=hwmon"
        return 0
    fi

    say "建系统组 $UDEV_GROUP（已存在则沿用）"
    run_root groupadd -f "$UDEV_GROUP" || say "建组失败，继续（规则里的 GROUP 需已存在）"

    if [ "$TARGET_USER" = "root" ]; then
        say "以 root 直接运行，无法判断要加组的用户；如需要请手动：sudo usermod -aG $UDEV_GROUP <用户名>"
    else
        say "把 $TARGET_USER 加进 $UDEV_GROUP 组（重新登录后生效）"
        run_root usermod -aG "$UDEV_GROUP" "$TARGET_USER" || say "加组失败，继续"
    fi

    say "安装 udev 规则 $UDEV_RULES_PATH"
    run_root install -D -m 644 "$rules" "$UDEV_RULES_PATH" \
        || run_root cp "$rules" "$UDEV_RULES_PATH" \
        || { say "写不进 $UDEV_RULES_PATH，跳过"; return 0; }

    say "重载 udev 规则"
    run_root udevadm control --reload-rules || true
    run_root udevadm trigger --subsystem-match=hwmon || true
    say "udev 装好了：pwm* 现在对 $UDEV_GROUP 组可写（重新登录后生效）"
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

    # 收尾：只删自己建的空目录（非空会保留）；$PREFIX 本身可能是 ~/.local 这类共用目录，不回收到它
    local d
    for d in "$ICON_DIR" "$PREFIX/share/icons/hicolor/512x512" \
             "$PREFIX/share/icons/hicolor" "$PREFIX/share/icons" \
             "$APPLICATIONS_DIR" "$PREFIX/share" "$BIN_DIR" "$PREFIX/opt"; do
        if [ -d "$d" ]; then
            rmdir --ignore-fail-on-non-empty "$d" 2>/dev/null || true
        fi
    done

    say "卸载完成。用户配置（~/.config/fanito）原样保留，需要清可手动删"
}

# ------------------------------------------------------------------ 参数
while [ $# -gt 0 ]; do
    case "$1" in
        --src)
            [ $# -ge 2 ] || die "--src 后面要跟目录或 tar.gz"
            SRC_ARG="$2"
            SRC_GIVEN=1
            shift 2
            ;;
        --src=*)
            SRC_ARG="${1#*=}"
            SRC_GIVEN=1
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
            SRC_GIVEN=1
            shift
            ;;
    esac
done

# 显式给了 --src 但值为空：当成错误，不要静默回退到脚本同级目录
if [ "$SRC_GIVEN" -eq 1 ] && [ -z "$SRC_ARG" ]; then
    die "--src 的值不能为空"
fi

if [ "$DO_UNINSTALL" -eq 1 ]; then
    uninstall_all
else
    install_app
fi