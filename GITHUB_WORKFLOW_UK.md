# Робота з NOMAD через GitHub

## Перший запуск

1. Створіть на GitHub репозиторій `NOMAD` без додавання README, ліцензії чи `.gitignore` (вони вже є локально).
2. У PowerShell відкрийте папку проєкту: `cd "D:\NOMAD AI CHAT\NOMAD"`.
3. Підключіть адресу репозиторію (замініть `ВАШ_ЛОГІН` на ваш логін GitHub):

   ```powershell
   git remote add origin https://github.com/ВАШ_ЛОГІН/NOMAD.git
   git branch -M main
   git push -u origin main
   ```

4. Якщо Git попросить авторизуватися, увійдіть через браузер.

## Щоденна робота

Перед початком роботи отримайте зміни з GitHub:

```powershell
git pull
```

Після змін збережіть їх і завантажте на GitHub:

```powershell
git add .
git commit -m "Коротко про зміни"
git push
```

## Важливо

GitHub — це копія з історією змін, а не віддалене керування файлами на вашому ПК. Після завантаження можна редагувати файли у вебінтерфейсі GitHub; щоб отримати такі зміни на ПК, виконайте `git pull`.

Не завантажуйте `config/nomad.local.json`, `.env`, базу даних та інші локальні дані. У `config/nomad.local.json` може зберігатися токен.
