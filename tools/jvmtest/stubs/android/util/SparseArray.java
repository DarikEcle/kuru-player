package android.util;

import java.util.TreeMap;

/** Minimal in-memory SparseArray used by the JVM test harness. */
public class SparseArray<E> {
    private final TreeMap<Integer, E> map = new TreeMap<>();

    public SparseArray() {}
    public SparseArray(int initialCapacity) {}

    public E get(int key) { return map.get(key); }
    public E get(int key, E valueIfKeyNotFound) {
        if (map.containsKey(key)) return map.get(key);
        return valueIfKeyNotFound;
    }
    public void put(int key, E value) { map.put(key, value); }
    public void append(int key, E value) { map.put(key, value); }
    public void delete(int key) { map.remove(key); }
    public void remove(int key) { map.remove(key); }
    public void removeAt(int index) {
        int i = 0;
        for (Integer k : map.keySet()) {
            if (i == index) { map.remove(k); return; }
            i++;
        }
    }
    public void clear() { map.clear(); }
    public int size() { return map.size(); }
    public int indexOfKey(int key) {
        int i = 0;
        for (Integer k : map.keySet()) {
            if (k == key) return i;
            i++;
        }
        return -1;
    }
    public int keyAt(int index) {
        int i = 0;
        for (Integer k : map.keySet()) {
            if (i == index) return k;
            i++;
        }
        return 0;
    }
    public E valueAt(int index) {
        int i = 0;
        for (E v : map.values()) {
            if (i == index) return v;
            i++;
        }
        return null;
    }
    public void setValueAt(int index, E value) {
        int i = 0;
        for (Integer k : map.keySet()) {
            if (i == index) { map.put(k, value); return; }
            i++;
        }
    }
    public int indexOfValue(E value) {
        int i = 0;
        for (E v : map.values()) {
            if (v == value) return i;
            i++;
        }
        return -1;
    }
}
