# 배경음 생성 스크립트

필요: python3, numpy, scipy (mp3 변환은 ffmpeg)

- bgm_floor1.py : 1층 단계 (bgm_floor1)
- bgm_boss.py : 보스 11/18/25번 (bgm_boss)
- bgm_tracks.py : 층 단계 2~4, 튜토리얼 4곡, 시작 화면, 스테이지 선택, 100번 최종 보스

실행하면 같은 폴더의 out/ 에 wav 가 생성됩니다. mp3 변환 예:
ffmpeg -i out/bgm_floor1.wav -b:a 192k bgm_floor1.mp3
