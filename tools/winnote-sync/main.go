package main

// winnote-sync: WinNote 4.0 网盘同步 sidecar。
// 一行一个 JSON 请求（stdin），一行一个事件/结果（stdout）。
// 只做单向镜像：push = 云端变成和本地一样；pull = 下载云端到 staging。
// 不合并、不自动同步、不改本地数据文件夹（pull 只写 staging）。

import (
	"bufio"
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"
)

const notesFile = "notes.json"

var scopeDirs = []string{"images", "files", "appearance", "vault-media"}

type Request struct {
	ID       int      `json:"id"`
	Cmd      string   `json:"cmd"`
	Target   int      `json:"target"`
	Backend  string   `json:"backend"`
	Remote   string   `json:"remote"`
	Username string   `json:"username"`
	Password string   `json:"password"`
	Local    string   `json:"local"`
	Staging  string   `json:"staging"`
	Exclude  []string `json:"exclude"`
}

type FileInfo struct {
	Rel  string
	Size int64
}

type progress struct {
	ID    int    `json:"id"`
	Event string `json:"event"`
	Phase string `json:"phase"`
	Done  int    `json:"done"`
	Total int    `json:"total"`
}

type result struct {
	ID         int    `json:"id"`
	OK         bool   `json:"ok"`
	Error      string `json:"error,omitempty"`
	Uploaded   int    `json:"uploaded,omitempty"`
	Downloaded int    `json:"downloaded,omitempty"`
	Deleted    int    `json:"deleted,omitempty"`
	Skipped    int    `json:"skipped,omitempty"`
	Staging    string `json:"staging,omitempty"`
}

var (
	outMu sync.Mutex
	out   = bufio.NewWriter(os.Stdout)
	runMu sync.Mutex
	running = map[int]context.CancelFunc{}
)

func emit(v any) {
	outMu.Lock()
	defer outMu.Unlock()
	b, err := json.Marshal(v)
	if err != nil {
		return
	}
	out.Write(b)
	out.WriteByte('\n')
	out.Flush()
}

func emitProgress(id int, phase string, done, total int) {
	emit(progress{ID: id, Event: "progress", Phase: phase, Done: done, Total: total})
}

func main() {
	jobs := make(chan Request, 16)
	go readLoop(jobs)
	for req := range jobs {
		handle(req)
	}
}

func readLoop(jobs chan<- Request) {
	defer close(jobs)
	scanner := bufio.NewScanner(os.Stdin)
	scanner.Buffer(make([]byte, 64*1024), 16*1024*1024)
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if line == "" {
			continue
		}
		var req Request
		if err := json.Unmarshal([]byte(line), &req); err != nil {
			continue
		}
		if req.Cmd == "cancel" {
			runMu.Lock()
			if cancel, ok := running[req.Target]; ok {
				cancel()
			}
			runMu.Unlock()
			continue
		}
		if req.Cmd == "ping" {
			emit(map[string]any{"id": req.ID, "ok": true})
			continue
		}
		jobs <- req
	}
}

func handle(req Request) {
	ctx, cancel := context.WithCancel(context.Background())
	runMu.Lock()
	running[req.ID] = cancel
	runMu.Unlock()
	defer func() {
		runMu.Lock()
		delete(running, req.ID)
		runMu.Unlock()
		cancel()
	}()

	var res result
	switch req.Cmd {
	case "test":
		res = doTest(ctx, req)
	case "push":
		res = doPush(ctx, req)
	case "pull":
		res = doPull(ctx, req)
	default:
		res = result{ID: req.ID, OK: false, Error: "unknown cmd: " + req.Cmd}
	}
	emit(res)
}

func fail(id int, err error) result {
	return result{ID: id, OK: false, Error: err.Error()}
}

func newRemote(req Request) (Remote, error) {
	switch strings.ToLower(req.Backend) {
	case "", "webdav":
		return newDavRemote(req.Remote, req.Username, req.Password)
	case "folder":
		if strings.TrimSpace(req.Remote) == "" {
			return nil, errors.New("同步文件夹路径为空")
		}
		return &folderRemote{Root: req.Remote}, nil
	default:
		return nil, fmt.Errorf("不支持的后端: %s", req.Backend)
	}
}

func doTest(ctx context.Context, req Request) result {
	r, err := newRemote(req)
	if err != nil {
		return fail(req.ID, err)
	}
	if err := r.Test(ctx); err != nil {
		return fail(req.ID, err)
	}
	return result{ID: req.ID, OK: true}
}

func doPush(ctx context.Context, req Request) result {
	if strings.TrimSpace(req.Local) == "" {
		return fail(req.ID, errors.New("本地数据文件夹为空"))
	}
	r, err := newRemote(req)
	if err != nil {
		return fail(req.ID, err)
	}
	if err := r.Test(ctx); err != nil {
		return fail(req.ID, err)
	}

	local, err := scanLocal(req.Local)
	if err != nil {
		return fail(req.ID, err)
	}
	remote, err := r.List(ctx)
	if err != nil {
		return fail(req.ID, err)
	}

	localMap := map[string]FileInfo{}
	for _, f := range local {
		localMap[f.Rel] = f
	}
	remoteMap := map[string]FileInfo{}
	for _, f := range remote {
		remoteMap[f.Rel] = f
	}

	total := len(local) + 1
	done := 0
	uploaded, skipped, deleted := 0, 0, 0

	uploadOne := func(f FileInfo) error {
		src := filepath.Join(req.Local, filepath.FromSlash(f.Rel))
		if err := r.Put(ctx, f.Rel, src); err != nil {
			return fmt.Errorf("上传 %s 失败: %w", f.Rel, err)
		}
		uploaded++
		done++
		emitProgress(req.ID, "upload", done, total)
		return nil
	}

	// 先传图片/附件，最后传 notes.json，避免笔记引用了还没上传的文件
	for _, f := range local {
		if f.Rel == notesFile {
			continue
		}
		if rf, ok := remoteMap[f.Rel]; ok && rf.Size == f.Size {
			skipped++
			done++
			emitProgress(req.ID, "upload", done, total)
			continue
		}
		if err := uploadOne(f); err != nil {
			return fail(req.ID, err)
		}
	}
	if f, ok := localMap[notesFile]; ok {
		if rf, ok := remoteMap[notesFile]; ok && rf.Size == f.Size {
			skipped++
			done++
			emitProgress(req.ID, "upload", done, total)
		} else if err := uploadOne(f); err != nil {
			return fail(req.ID, err)
		}
	}

	// 删除云端多出来的文件，保持镜像
	for _, rf := range remote {
		if _, ok := localMap[rf.Rel]; ok {
			continue
		}
		if err := r.Delete(ctx, rf.Rel); err != nil {
			return fail(req.ID, fmt.Errorf("删除远端 %s 失败: %w", rf.Rel, err))
		}
		deleted++
	}

	return result{ID: req.ID, OK: true, Uploaded: uploaded, Deleted: deleted, Skipped: skipped}
}

func doPull(ctx context.Context, req Request) result {
	if strings.TrimSpace(req.Staging) == "" {
		return fail(req.ID, errors.New("staging 目录为空"))
	}
	r, err := newRemote(req)
	if err != nil {
		return fail(req.ID, err)
	}
	if err := r.Test(ctx); err != nil {
		return fail(req.ID, err)
	}
	remote, err := r.List(ctx)
	if err != nil {
		return fail(req.ID, err)
	}
	if len(remote) == 0 {
		return fail(req.ID, errors.New("云端为空，先上传一次"))
	}
	hasNotes := false
	for _, f := range remote {
		if f.Rel == notesFile {
			hasNotes = true
			break
		}
	}
	if !hasNotes {
		return fail(req.ID, errors.New("云端缺少 notes.json"))
	}

	if err := os.RemoveAll(req.Staging); err != nil {
		return fail(req.ID, err)
	}
	if err := os.MkdirAll(req.Staging, 0o755); err != nil {
		return fail(req.ID, err)
	}

	total := len(remote)
	done := 0
	downloaded := 0
	for _, f := range remote {
		dst := filepath.Join(req.Staging, filepath.FromSlash(f.Rel))
		if err := r.Get(ctx, f.Rel, dst); err != nil {
			return fail(req.ID, fmt.Errorf("下载 %s 失败: %w", f.Rel, err))
		}
		downloaded++
		done++
		emitProgress(req.ID, "download", done, total)
	}

	return result{ID: req.ID, OK: true, Downloaded: downloaded, Staging: req.Staging}
}

func inScope(rel string) bool {
	rel = strings.TrimPrefix(strings.ReplaceAll(rel, "\\", "/"), "/")
	if rel == notesFile {
		return true
	}
	for _, d := range scopeDirs {
		if strings.HasPrefix(rel, d+"/") {
			return true
		}
	}
	return false
}

func scanLocal(root string) ([]FileInfo, error) {
	root = filepath.Clean(root)
	var files []FileInfo
	add := func(full string) {
		st, err := os.Stat(full)
		if err != nil || st.IsDir() {
			return
		}
		rel, err := filepath.Rel(root, full)
		if err != nil {
			return
		}
		files = append(files, FileInfo{Rel: filepath.ToSlash(rel), Size: st.Size()})
	}
	add(filepath.Join(root, notesFile))
	for _, d := range scopeDirs {
		base := filepath.Join(root, d)
		_ = filepath.WalkDir(base, func(p string, de os.DirEntry, err error) error {
			if err != nil || de.IsDir() {
				return nil
			}
			name := strings.ToLower(de.Name())
			if strings.HasSuffix(name, ".tmp") {
				return nil
			}
			add(p)
			return nil
		})
	}
	sort.Slice(files, func(i, j int) bool { return files[i].Rel < files[j].Rel })
	return files, nil
}

type Remote interface {
	Test(ctx context.Context) error
	List(ctx context.Context) ([]FileInfo, error)
	Get(ctx context.Context, rel, dst string) error
	Put(ctx context.Context, rel, src string) error
	Delete(ctx context.Context, rel string) error
}

// ---------- folder backend ----------

type folderRemote struct {
	Root string
}

func (f *folderRemote) Test(ctx context.Context) error {
	return os.MkdirAll(f.Root, 0o755)
}

func (f *folderRemote) List(ctx context.Context) ([]FileInfo, error) {
	var files []FileInfo
	err := filepath.WalkDir(f.Root, func(p string, de os.DirEntry, err error) error {
		if err != nil || de.IsDir() {
			return nil
		}
		rel, err := filepath.Rel(f.Root, p)
		if err != nil {
			return nil
		}
		rel = filepath.ToSlash(rel)
		if !inScope(rel) || strings.HasSuffix(strings.ToLower(rel), ".tmp") {
			return nil
		}
		st, err := de.Info()
		if err != nil {
			return nil
		}
		files = append(files, FileInfo{Rel: rel, Size: st.Size()})
		return nil
	})
	sort.Slice(files, func(i, j int) bool { return files[i].Rel < files[j].Rel })
	return files, err
}

func (f *folderRemote) Get(ctx context.Context, rel, dst string) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	return copyFile(filepath.Join(f.Root, filepath.FromSlash(rel)), dst)
}

func (f *folderRemote) Put(ctx context.Context, rel, src string) error {
	dst := filepath.Join(f.Root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	tmp := dst + ".tmp"
	if err := copyFile(src, tmp); err != nil {
		return err
	}
	return os.Rename(tmp, dst)
}

func (f *folderRemote) Delete(ctx context.Context, rel string) error {
	err := os.Remove(filepath.Join(f.Root, filepath.FromSlash(rel)))
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	return err
}

func copyFile(src, dst string) error {
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.Create(dst)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}

// ---------- WebDAV backend ----------

type davRemote struct {
	base   *url.URL
	user   string
	pass   string
	client *http.Client
}

func newDavRemote(raw, user, pass string) (*davRemote, error) {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return nil, errors.New("远端地址为空")
	}
	u, err := url.Parse(raw)
	if err != nil || u.Scheme == "" || u.Host == "" {
		return nil, errors.New("远端地址不是有效的 URL")
	}
	return &davRemote{
		base:   u,
		user:   user,
		pass:   pass,
		client: &http.Client{Timeout: 120 * time.Second},
	}, nil
}

func (d *davRemote) urlFor(rel string) string {
	u := *d.base
	p := strings.TrimSuffix(u.Path, "/")
	if rel != "" {
		p += "/" + escapePath(rel)
	}
	u.Path = p
	u.RawPath = ""
	return u.String()
}

func escapePath(rel string) string {
	parts := strings.Split(rel, "/")
	for i, p := range parts {
		parts[i] = url.PathEscape(p)
	}
	return strings.Join(parts, "/")
}

func (d *davRemote) do(ctx context.Context, method, target string, body io.Reader, depth string) (*http.Response, error) {
	req, err := http.NewRequestWithContext(ctx, method, target, body)
	if err != nil {
		return nil, err
	}
	if d.user != "" {
		req.SetBasicAuth(d.user, d.pass)
	}
	if depth != "" {
		req.Header.Set("Depth", depth)
	}
	if method == "PROPFIND" {
		req.Header.Set("Content-Type", "text/xml; charset=utf-8")
	}
	return d.client.Do(req)
}

type davMS struct {
	Responses []davResponse `xml:"response"`
}

type davResponse struct {
	Href      string   `xml:"href"`
	Propstats []davPropstat `xml:"propstat"`
}

type davPropstat struct {
	Prop   davProp `xml:"prop"`
	Status string  `xml:"status"`
}

type davProp struct {
	Length       int64  `xml:"getcontentlength"`
	ResourceType davRes `xml:"resourcetype"`
}

type davRes struct {
	Collection *struct{} `xml:"collection"`
}

func (d *davRemote) propfind(ctx context.Context, rel, depth string) ([]davResponse, error) {
	body := strings.NewReader(`<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>`)
	resp, err := d.do(ctx, "PROPFIND", d.urlFor(rel), body, depth)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	switch resp.StatusCode {
	case http.StatusMultiStatus:
	case http.StatusUnauthorized:
		return nil, errors.New("认证失败（401），检查用户名和密码")
	case http.StatusNotFound:
		return nil, os.ErrNotExist
	default:
		return nil, fmt.Errorf("WebDAV 返回 %d", resp.StatusCode)
	}
	data, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return nil, err
	}
	var ms davMS
	if err := xml.Unmarshal(data, &ms); err != nil {
		return nil, err
	}
	return ms.Responses, nil
}

func (d *davRemote) relFromHref(href string) (string, bool) {
	u, err := url.Parse(href)
	if err != nil {
		return "", false
	}
	p := u.Path
	base := strings.TrimSuffix(d.base.Path, "/")
	if !strings.HasPrefix(p, base) {
		return "", false
	}
	p = strings.TrimPrefix(p, base)
	p = strings.Trim(p, "/")
	dec, err := url.PathUnescape(p)
	if err != nil {
		dec = p
	}
	return dec, true
}

func (d *davRemote) List(ctx context.Context) ([]FileInfo, error) {
	var files []FileInfo
	var walk func(rel string) error
	walk = func(rel string) error {
		entries, err := d.propfind(ctx, rel, "1")
		if err != nil {
			if errors.Is(err, os.ErrNotExist) && rel == "" {
				return errors.New("远端目录不存在")
			}
			return err
		}
		for _, e := range entries {
			child, ok := d.relFromHref(e.Href)
			if !ok || child == rel || child == "" {
				continue
			}
			if !inScope(child) {
				continue
			}
			isDir := false
			var size int64
			for _, ps := range e.Propstats {
				if ps.Prop.ResourceType.Collection != nil {
					isDir = true
				}
				size = ps.Prop.Length
			}
			if isDir {
				if err := walk(child); err != nil {
					return err
				}
				continue
			}
			files = append(files, FileInfo{Rel: child, Size: size})
		}
		return nil
	}
	if err := walk(""); err != nil {
		return nil, err
	}
	sort.Slice(files, func(i, j int) bool { return files[i].Rel < files[j].Rel })
	return files, nil
}

func (d *davRemote) ensureBase(ctx context.Context) error {
	if _, err := d.propfind(ctx, "", "0"); err == nil {
		return nil
	} else if !errors.Is(err, os.ErrNotExist) {
		return err
	}
	// 逐级创建
	segs := strings.Split(strings.Trim(d.base.Path, "/"), "/")
	for i := 1; i <= len(segs); i++ {
		u := *d.base
		u.Path = "/" + strings.Join(segs[:i], "/")
		u.RawPath = ""
		req, _ := http.NewRequestWithContext(ctx, "MKCOL", u.String(), nil)
		if d.user != "" {
			req.SetBasicAuth(d.user, d.pass)
		}
		resp, err := d.client.Do(req)
		if err != nil {
			return err
		}
		io.Copy(io.Discard, resp.Body)
		resp.Body.Close()
		if resp.StatusCode >= 400 && resp.StatusCode != http.StatusMethodNotAllowed && resp.StatusCode != http.StatusConflict {
			return fmt.Errorf("创建远端目录失败: %d", resp.StatusCode)
		}
	}
	return nil
}

func (d *davRemote) Test(ctx context.Context) error {
	if err := d.ensureBase(ctx); err != nil {
		return err
	}
	_, err := d.propfind(ctx, "", "0")
	return err
}

func (d *davRemote) Get(ctx context.Context, rel, dst string) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	resp, err := d.do(ctx, "GET", d.urlFor(rel), nil, "")
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode == http.StatusUnauthorized {
		return errors.New("认证失败（401）")
	}
	if resp.StatusCode != http.StatusOK {
		return fmt.Errorf("下载返回 %d", resp.StatusCode)
	}
	tmp := dst + ".tmp"
	out, err := os.Create(tmp)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, resp.Body); err != nil {
		out.Close()
		return err
	}
	if err := out.Close(); err != nil {
		return err
	}
	return os.Rename(tmp, dst)
}

func (d *davRemote) Put(ctx context.Context, rel, src string) error {
	st, err := os.Stat(src)
	if err != nil {
		return err
	}
	f, err := os.Open(src)
	if err != nil {
		return err
	}
	defer f.Close()
	req, err := http.NewRequestWithContext(ctx, "PUT", d.urlFor(rel), f)
	if err != nil {
		return err
	}
	req.ContentLength = st.Size()
	if d.user != "" {
		req.SetBasicAuth(d.user, d.pass)
	}
	resp, err := d.client.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	io.Copy(io.Discard, resp.Body)
	switch resp.StatusCode {
	case http.StatusOK, http.StatusCreated, http.StatusNoContent:
		return nil
	case http.StatusUnauthorized:
		return errors.New("认证失败（401）")
	default:
		return fmt.Errorf("上传返回 %d", resp.StatusCode)
	}
}

func (d *davRemote) Delete(ctx context.Context, rel string) error {
	resp, err := d.do(ctx, "DELETE", d.urlFor(rel), nil, "")
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	io.Copy(io.Discard, resp.Body)
	if resp.StatusCode == http.StatusNotFound {
		return nil
	}
	if resp.StatusCode >= 300 {
		return fmt.Errorf("删除返回 %d", resp.StatusCode)
	}
	return nil
}

var _ = path.Join
