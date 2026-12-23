// Command tssharp-lsporacle decodes and re-encodes JSON with TypeScript's own lsproto package, for comparison with the
// C# codec (see scripts/lsp_codec_diff.py). It is built inside the reference checkout by scripts/build_lsp_oracle.py,
// which also generates types.go.
//
// Each input line is a type name, a tab and base64 JSON; each output line is "ok" or "err", a tab and base64 text: the
// value encoded again, or the error message.
package main

import (
	"bufio"
	"encoding/base64"
	"fmt"
	"os"
	"strings"
	"time"

	"github.com/microsoft/TypeScript/tsc/internal/json"
	"github.com/microsoft/TypeScript/tsc/internal/jsonrpc"
	"github.com/microsoft/TypeScript/tsc/internal/lsp/lsproto"
)

func roundTrip[T any](data []byte) (string, error) {
	var v T
	if err := json.Unmarshal(data, &v); err != nil {
		return "", err
	}
	return encode(v)
}

func encode(v any) (string, error) {
	out, err := json.Marshal(v, json.Deterministic(true))
	return string(out), err
}

func params[T any](data []byte) (string, error) {
	request := &lsproto.RequestMessage{Method: "test"}
	if len(data) != 0 {
		request.Params = json.Value(data)
	}
	v, err := request.UnmarshalParams[T]()
	if err != nil {
		return "", err
	}
	return encode(v)
}

// special holds the checks that are no plain round trip.
var special = map[string]func(data []byte) (string, error){
	"message": func(data []byte) (string, error) {
		var m lsproto.Message
		if err := json.Unmarshal(data, &m); err != nil {
			return "", err
		}
		out, err := encode(&m)
		return fmt.Sprint(m.Kind, " ", out), err
	},
	"resolved": func(data []byte) (string, error) {
		var caps lsproto.ClientCapabilities
		if err := json.Unmarshal(data, &caps); err != nil {
			return "", err
		}
		resolved := caps.Resolve()
		out, err := json.MarshalIndent(&resolved, "", "\t")
		return string(out), err
	},
	"noparams": func(data []byte) (string, error) {
		return encode(lsproto.ShutdownInfo.NewRequestMessage(jsonrpc.NewIDInt(1), lsproto.NoParams{}))
	},
	"fileName": func(data []byte) (s string, err error) {
		defer func() {
			if r := recover(); r != nil {
				err = fmt.Errorf("%v", r)
			}
		}()
		uri := lsproto.DocumentUri(data)
		path := uri.Path()
		return path.AsString(), nil
	},
	"dynamicUri": func(data []byte) (s string, err error) {
		var uri lsproto.DocumentUri
		if err := json.Unmarshal(data, &uri); err != nil {
			return "", err
		}
		defer func() {
			if r := recover(); r != nil {
				err = fmt.Errorf("%v", r)
			}
		}()
		path := uri.Path()
		back, ok := lsproto.TryDynamicFileNameToDocumentUri(path)
		return fmt.Sprint(path.AsString(), " ", back, " ", ok), nil
	},
}

func bench(name string, file string) {
	data, err := os.ReadFile(file)
	if err != nil {
		panic(err)
	}
	var list lsproto.CompletionList
	if err := json.Unmarshal(data, &list); err != nil {
		panic(err)
	}
	const rounds = 2000
	for range 3 {
		start := time.Now()
		for range rounds {
			if _, err := json.Marshal(&list); err != nil {
				panic(err)
			}
		}
		write := time.Since(start)
		start = time.Now()
		for range rounds {
			var v lsproto.CompletionList
			if err := json.Unmarshal(data, &v); err != nil {
				panic(err)
			}
		}
		fmt.Printf("write %.3f ms, read %.3f ms\n", float64(write.Microseconds())/rounds/1000, float64(time.Since(start).Microseconds())/rounds/1000)
	}
}

func main() {
	if len(os.Args) == 3 && os.Args[1] == "bench" {
		bench(os.Args[1], os.Args[2])
		return
	}
	in := bufio.NewReaderSize(os.Stdin, 1<<20)
	out := bufio.NewWriterSize(os.Stdout, 1<<20)
	defer out.Flush()
	for {
		line, err := in.ReadString('\n')
		if err != nil {
			return
		}
		name, text, _ := strings.Cut(strings.TrimSuffix(line, "\n"), "\t")
		data, err := base64.StdEncoding.DecodeString(text)
		if err != nil {
			panic(err)
		}
		run := types[name]
		if run == nil {
			run = special[name]
		}
		if run == nil {
			panic("unknown type " + name)
		}
		status := "ok"
		result, err := safely(run, data)
		if err != nil {
			status, result = "err", err.Error()
		}
		fmt.Fprintf(out, "%s\t%s\n", status, base64.StdEncoding.EncodeToString([]byte(result)))
	}
}

func safely(run func([]byte) (string, error), data []byte) (s string, err error) {
	defer func() {
		if r := recover(); r != nil {
			err = fmt.Errorf("panic: %v", r)
		}
	}()
	return run(data)
}
