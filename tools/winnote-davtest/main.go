package main

// 本地 WebDAV 测试服务器，只用于开发验证。
import (
	"log"
	"net/http"
	"os"

	"golang.org/x/net/webdav"
)

func main() {
	root := "."
	if len(os.Args) > 1 {
		root = os.Args[1]
	}
	if err := os.MkdirAll(root, 0o755); err != nil {
		log.Fatal(err)
	}
	handler := &webdav.Handler{
		FileSystem: webdav.Dir(root),
		LockSystem: webdav.NewMemLS(),
	}
	log.Println("dav root:", root, "addr: 127.0.0.1:9333")
	log.Fatal(http.ListenAndServe("127.0.0.1:9333", handler))
}
