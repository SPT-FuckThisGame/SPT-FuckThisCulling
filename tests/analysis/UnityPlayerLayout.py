"""Read-only UnityPlayer PDB/disassembly evidence; Python 3 standard library only.

Run on Windows x64 with --spt (or TARKOV_SPT_INSTALL). Raw outputs are gitignored.
Use repeatable --function with exact symbols.csv names to follow callee chains.
"""
import argparse
import bisect
import csv
import ctypes
from ctypes import wintypes as w
import hashlib
import json
import os
import pathlib
import re
import struct
import subprocess
import sys
import urllib.error
import urllib.request
import uuid


ROOT = pathlib.Path(__file__).resolve().parents[2]
PDB_NAME = 'UnityPlayer_Win64_player_mono_x64.pdb'
PDB_ID = 'BD9605D7A8BC4F21AF766D4707334ADC1'


class LayoutError(Exception):
    def __init__(self, message, code):
        super().__init__(message)
        self.code = code


def pe_identity(path):
    data = path.read_bytes()
    if data[:2] != b'MZ':
        raise LayoutError('not a PE image: ' + str(path), 3)
    pe = struct.unpack_from('<I', data, 0x3c)[0]
    if data[pe:pe + 4] != b'PE\0\0':
        raise LayoutError('invalid PE signature', 3)
    machine, sections = struct.unpack_from('<HH', data, pe + 4)
    optional_size = struct.unpack_from('<H', data, pe + 20)[0]
    optional = pe + 24
    if machine != 0x8664 or struct.unpack_from('<H', data, optional)[0] != 0x20b:
        raise LayoutError('UnityPlayer must be an x64 PE32+ image', 3)
    base = struct.unpack_from('<Q', data, optional + 24)[0]
    size = struct.unpack_from('<I', data, optional + 56)[0]
    section_table = optional + optional_size

    def file_offset(rva):
        for index in range(sections):
            entry = section_table + index * 40
            virtual_size, virtual, raw_size, raw = struct.unpack_from('<IIII', data, entry + 8)
            if virtual <= rva < virtual + max(virtual_size, raw_size):
                if rva - virtual >= raw_size:
                    break
                return raw + rva - virtual
        raise LayoutError('PE RVA has no file data: 0x%X' % rva, 3)

    debug_rva, debug_size = struct.unpack_from('<II', data, optional + 112 + 6 * 8)
    debug = file_offset(debug_rva)
    for offset in range(debug, debug + debug_size, 28):
        kind, length, _, raw = struct.unpack_from('<IIII', data, offset + 12)
        if kind != 2 or data[raw:raw + 4] != b'RSDS':
            continue
        guid = uuid.UUID(bytes_le=data[raw + 4:raw + 20])
        age = struct.unpack_from('<I', data, raw + 20)[0]
        name = data[raw + 24:raw + length].split(b'\0', 1)[0].decode('utf-8')
        name = name.replace('\\', '/').rsplit('/', 1)[-1]
        identity = guid.hex.upper() + str(age)
        if name != PDB_NAME or identity != PDB_ID:
            raise LayoutError('unexpected UnityPlayer build ' + identity + ' (' + name + ')', 3)
        return dict(dll=str(path), size=len(data), sha256=hashlib.sha256(data).hexdigest(),
                    pdb=name, id=identity, imageBase=base, sizeOfImage=size), guid, age
    raise LayoutError('unexpected UnityPlayer build: RSDS record missing', 3)


def download_pdb(out):
    directory = out / 'symbols' / PDB_NAME / PDB_ID
    directory.mkdir(parents=True, exist_ok=True)
    pdb = directory / PDB_NAME
    if pdb.is_file():
        return pdb
    url = 'https://symbolserver.unity3d.com/%s/%s/%s' % (PDB_NAME, PDB_ID, PDB_NAME)

    def fetch(address, destination):
        temporary = destination.with_suffix(destination.suffix + '.download')
        try:
            with urllib.request.urlopen(address, timeout=120) as response, temporary.open('wb') as target:
                while True:
                    block = response.read(1024 * 1024)
                    if not block:
                        break
                    target.write(block)
            temporary.replace(destination)
        finally:
            temporary.unlink(missing_ok=True)

    try:
        fetch(url, pdb)
    except urllib.error.HTTPError as error:
        if error.code != 404:
            raise LayoutError('PDB download failed: ' + str(error), 4) from error
        compressed = directory / (PDB_NAME[:-1] + '_')
        try:
            fetch(url[:-1] + '_', compressed)
            subprocess.run(['expand.exe', str(compressed), str(pdb)], check=True,
                           capture_output=True, text=True)
        except (urllib.error.URLError, subprocess.CalledProcessError) as fallback:
            raise LayoutError('PDB unavailable: ' + str(fallback), 4) from fallback
    except urllib.error.URLError as error:
        raise LayoutError('PDB download failed: ' + str(error), 4) from error
    return pdb


class GUID(ctypes.Structure):
    _fields_ = [('Data1', w.DWORD), ('Data2', w.WORD), ('Data3', w.WORD), ('Data4', w.BYTE * 8)]


class Symbol(ctypes.Structure):
    _fields_ = [('SizeOfStruct', w.ULONG), ('TypeIndex', w.ULONG), ('Reserved', ctypes.c_ulonglong * 2),
                ('Index', w.ULONG), ('Size', w.ULONG), ('ModBase', ctypes.c_ulonglong),
                ('Flags', w.ULONG), ('Value', ctypes.c_ulonglong), ('Address', ctypes.c_ulonglong),
                ('Register', w.ULONG), ('Scope', w.ULONG), ('Tag', w.ULONG),
                ('NameLen', w.ULONG), ('MaxNameLen', w.ULONG), ('Name', w.WCHAR * 1)]


class Module(ctypes.Structure):
    _fields_ = [('SizeOfStruct', w.DWORD), ('BaseOfImage', ctypes.c_ulonglong),
                ('ImageSize', w.DWORD), ('TimeDateStamp', w.DWORD), ('CheckSum', w.DWORD),
                ('NumSyms', w.DWORD), ('SymType', w.DWORD), ('ModuleName', w.WCHAR * 32),
                ('ImageName', w.WCHAR * 256), ('LoadedImageName', w.WCHAR * 256),
                ('LoadedPdbName', w.WCHAR * 256), ('CVSig', w.DWORD), ('CVData', w.WCHAR * 780),
                ('PdbSig', w.DWORD), ('PdbSig70', GUID), ('PdbAge', w.DWORD),
                ('PdbUnmatched', w.BOOL), ('DbgUnmatched', w.BOOL), ('LineNumbers', w.BOOL),
                ('GlobalSymbols', w.BOOL), ('TypeInfo', w.BOOL), ('SourceIndexed', w.BOOL),
                ('Publics', w.BOOL), ('MachineType', w.DWORD), ('Reserved', w.DWORD)]


class Symbols:
    def __init__(self, dll, identity, guid, age, pdb):
        self.api = ctypes.WinDLL(str(pathlib.Path(os.environ['SystemRoot']) / 'System32' / 'dbghelp.dll'),
                                 use_last_error=True)
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        kernel.GetCurrentProcess.restype = w.HANDLE
        self.process = kernel.GetCurrentProcess()
        self.callback_type = ctypes.WINFUNCTYPE(w.BOOL, ctypes.POINTER(Symbol), w.ULONG, w.LPVOID)
        self.bind('SymSetOptions', [w.DWORD], w.DWORD)
        self.bind('SymInitializeW', [w.HANDLE, w.LPCWSTR, w.BOOL], w.BOOL)
        self.bind('SymLoadModuleExW', [w.HANDLE, w.HANDLE, w.LPCWSTR, w.LPCWSTR,
                                     ctypes.c_ulonglong, w.DWORD, w.LPVOID, w.DWORD], ctypes.c_ulonglong)
        self.bind('SymGetModuleInfoW64', [w.HANDLE, ctypes.c_ulonglong, ctypes.POINTER(Module)], w.BOOL)
        self.bind('SymEnumSymbolsW', [w.HANDLE, ctypes.c_ulonglong, w.LPCWSTR,
                                     self.callback_type, w.LPVOID], w.BOOL)
        self.bind('SymCleanup', [w.HANDLE], w.BOOL)
        self.api.SymSetOptions(0x2 | 0x4 | 0x400)  # UNDNAME | DEFERRED_LOADS | EXACT_SYMBOLS
        if not self.api.SymInitializeW(self.process, str(pdb.parent), False):
            self.fail('SymInitializeW')
        self.base = self.api.SymLoadModuleExW(self.process, None, str(dll), None,
                                             identity['imageBase'], identity['sizeOfImage'], None, 0)
        if not self.base:
            self.fail('SymLoadModuleExW')
        # A module-info query alone leaves DEFERRED_LOADS at SymDeferred.
        self.all_symbols = self.enum('*')
        module = Module()
        module.SizeOfStruct = ctypes.sizeof(Module)
        if not self.api.SymGetModuleInfoW64(self.process, self.base, ctypes.byref(module)):
            self.fail('SymGetModuleInfoW64')
        if module.SymType != 3 or bytes(module.PdbSig70) != guid.bytes_le or module.PdbAge != age:
            raise LayoutError('PDB not loaded: SymType=%s GUID=%s age=%s' %
                              (module.SymType, uuid.UUID(bytes_le=bytes(module.PdbSig70)), module.PdbAge), 4)

    def bind(self, name, args, result):
        function = getattr(self.api, name)
        function.argtypes, function.restype = args, result

    def fail(self, operation):
        raise LayoutError('PDB not loaded: %s: %s' % (operation, ctypes.WinError(ctypes.get_last_error())), 4)

    def enum(self, mask):
        result = []

        @self.callback_type
        def callback(pointer, size, context):
            info = pointer.contents
            name = ctypes.wstring_at(ctypes.addressof(info) + Symbol.Name.offset, info.NameLen).rstrip('\0')
            result.append(dict(name=name, address=info.Address, size=info.Size, tag=info.Tag))
            return True

        if not self.api.SymEnumSymbolsW(self.process, self.base, mask, callback, None):
            self.fail('SymEnumSymbolsW ' + mask)
        return result

    def close(self):
        self.api.SymCleanup(self.process)


def dumpbin_path():
    vswhere = pathlib.Path(os.environ.get('ProgramFiles(x86)', 'C:/Program Files (x86)')) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    result = subprocess.run([str(vswhere), '-latest', '-products', '*', '-requires',
                             'Microsoft.VisualStudio.Component.VC.Tools.x86.x64', '-find',
                             r'VC\Tools\MSVC\**\bin\Hostx64\x64\dumpbin.exe'],
                            check=True, capture_output=True, text=True)
    paths = result.stdout.strip().splitlines()
    if not paths:
        raise LayoutError('MSVC x64 dumpbin.exe not found', 2)
    return paths[-1]


def write_csv(path, fields, rows):
    with path.open('w', newline='', encoding='utf-8') as target:
        writer = csv.DictWriter(target, fieldnames=fields)
        writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--spt', default=os.environ.get('TARKOV_SPT_INSTALL'))
    parser.add_argument('--out', type=pathlib.Path, default=ROOT / 'artifacts/native-layout')
    parser.add_argument('--patterns', type=pathlib.Path, default=ROOT / 'tests/analysis/unityplayer-symbols.json')
    parser.add_argument('--rva', action='append', type=lambda value: int(value, 0))
    parser.add_argument('--function', action='append', default=[], help='exact name from symbols.csv; repeatable')
    args = parser.parse_args()
    if not args.spt:
        parser.error('--spt or TARKOV_SPT_INSTALL is required')
    if os.name != 'nt' or ctypes.sizeof(ctypes.c_void_p) != 8:
        parser.error('Windows x64 Python is required')
    dll = pathlib.Path(args.spt).resolve() / 'UnityPlayer.dll'
    identity, guid, age = pe_identity(dll)
    args.out.mkdir(parents=True, exist_ok=True)
    (args.out / 'identity.json').write_text(json.dumps(identity, indent=2) + '\n', encoding='utf-8')
    pdb = download_pdb(args.out)
    symbols = Symbols(dll, identity, guid, age, pdb)
    try:
        all_symbols = sorted(symbols.all_symbols, key=lambda item: item['address'])
        addresses = sorted(set(item['address'] for item in all_symbols))

        def effective_size(item):
            if item['size']:
                return item['size']
            index = bisect.bisect_right(addresses, item['address'])
            following = addresses[index] if index < len(addresses) else symbols.base + identity['sizeOfImage']
            return max(0, min(following - item['address'], 16 * 1024))

        patterns = json.loads(args.patterns.read_text(encoding='utf-8'))
        rows, selected = [], {}
        for pattern in patterns:
            matches = symbols.enum(pattern)
            for item in matches:
                rows.append(dict(pattern=pattern, name=item['name'], rva='0x%X' % (item['address'] - symbols.base),
                                 size=effective_size(item), tag=item['tag']))
                if len(matches) <= 200 and item['tag'] in (5, 10):  # Function / PublicSymbol
                    selected[(item['address'], item['name'])] = item
            print('%s: %d symbols%s' % (pattern, len(matches), ' (CSV only; use --function)' if len(matches) > 200 else ''))
        for name in args.function:
            matches = [item for item in all_symbols if item['name'] == name]
            if not matches:
                raise LayoutError('exact function not found: ' + name, 2)
            for item in matches:
                selected[(item['address'], item['name'])] = item
                rows.append(dict(pattern='--function', name=item['name'], rva='0x%X' % (item['address'] - symbols.base),
                                 size=effective_size(item), tag=item['tag']))
        write_csv(args.out / 'symbols.csv', ['pattern', 'name', 'rva', 'size', 'tag'], rows)
        rvas = []
        for rva in args.rva if args.rva is not None else [0x1CF96A0]:
            index = bisect.bisect_right([item['address'] for item in all_symbols], symbols.base + rva) - 1
            item = all_symbols[index] if index >= 0 else None
            rvas.append(dict(rva='0x%X' % rva, symbol=item['name'] if item else '',
                             offset='0x%X' % (symbols.base + rva - item['address']) if item else ''))
        write_csv(args.out / 'rva.csv', ['rva', 'symbol', 'offset'], rvas)
        disasm = args.out / 'disasm'
        disasm.mkdir(exist_ok=True)
        dumpbin = dumpbin_path()
        for item in selected.values():
            size = effective_size(item)
            if size <= 0:
                continue
            # RVA suffix avoids overwriting distinct functions with identical sanitized names.
            name = re.sub(r'[^A-Za-z0-9_.-]', '_', item['name'])[:150]
            name += '_%X.asm' % (item['address'] - symbols.base)
            result = subprocess.run([dumpbin, '/DISASM', '/RANGE:0x%X,0x%X' %
                                     (item['address'], item['address'] + size), str(dll)],
                                    capture_output=True, text=True, check=True)
            (disasm / name).write_text(result.stdout, encoding='utf-8')
        print('UNITYPLAYER_LAYOUT_PASS id=%s symbols=%d disasm=%d out=%s' %
              (identity['id'], len(rows), len(selected), args.out))
    finally:
        symbols.close()
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except LayoutError as error:
        print(str(error), file=sys.stderr)
        sys.exit(error.code)
    except (OSError, ValueError, struct.error, subprocess.CalledProcessError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(2)
