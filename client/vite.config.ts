import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

// サーバー（ASP.NET Core）の開発用ポート。server/ReportManager.Api/Properties/launchSettings.json と合わせる
const apiServerUrl = "http://localhost:5241";

export default defineConfig({
	plugins: [react()],
	server: {
		proxy: {
			"/api": {
				target: apiServerUrl,
				// 文字列だけの書き方は changeOrigin: true になり、Host が localhost:5241 に書き換わる。
				// サーバーは Origin（http://localhost:5173）と Host を比べてよそのサイトからの送信を断るので、
				// 書き換わると開発中のアップロードがすべて 403 になる
				changeOrigin: false,
			},
		},
	},
	build: {
		// 組み立てた画面はサーバーが配るので、サーバーの wwwroot に出す
		outDir: "../server/ReportManager.Api/wwwroot",
		emptyOutDir: true,
	},
});
